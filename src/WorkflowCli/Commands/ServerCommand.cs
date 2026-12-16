using System.Diagnostics;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using WorkflowCore.Models;

namespace WorkflowCli.Commands;

/// <summary>Hosts a durable local engine and its separate execution dashboard until explicitly stopped.</summary>
public sealed class ServerCommand : ICliCommand
{
    /// <summary>Gets the discoverable command for long-running durable execution.</summary>
    public string Name => "server";
    /// <summary>Gets startup options without adding a separate command registration list.</summary>
    public string Usage => "workflow-cli server [--state-dir <directory>] [--port <0-65535>] [--allow-process] [--no-browser]";
    /// <summary>Places durable hosting after the definition editor.</summary>
    public int HelpOrder => 6;

    /// <summary>Starts one SQLite owner, loads saved definitions and exposes only a capability-protected loopback endpoint.</summary>
    public async Task<int> ExecuteAsync(string[] args)
    {
        var directory = Path.GetFullPath(".workflow-cli");
        var port = 0;
        var allowProcess = false;
        var noBrowser = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            if (!seen.Add(args[index])) throw new ArgumentException("Duplicate server option.");
            switch (args[index])
            {
                case "--state-dir" when index + 1 < args.Length: directory = Path.GetFullPath(args[++index]); break;
                case "--port" when index + 1 < args.Length:
                    if (!int.TryParse(args[++index], out port) || port is < 0 or > 65535)
                        throw new ArgumentException("Port must be from 0 through 65535.");
                    break;
                case "--allow-process": allowProcess = true; break;
                case "--no-browser": noBrowser = true; break;
                default: throw new ArgumentException(Usage);
            }
        }
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            using var runtime = new ExecutionRuntime(directory, allowProcess, cancellation.Token);
            var api = new ExecutionApi(runtime);
            using var server = EditorServer.Start("{}", "{}", api.Respond, port);
            var address = new Uri(server.Address, "?executions");
            Console.WriteLine($"Server: {address}");
            Console.WriteLine($"State: {directory}");
            Console.WriteLine("Keep the server URL private. Press Ctrl+C to stop; restart with the same state directory to recover.");
            if (!noBrowser)
            {
                try
                {
                    using var browser = Process.Start(new ProcessStartInfo(address.ToString()) { UseShellExecute = true });
                    if (browser is null) Console.Error.WriteLine("Could not open browser; use the server URL above.");
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Console.Error.WriteLine($"Could not open browser: {error.Message}. Use the server URL above.");
                }
            }
            try { await server.ServeAsync(cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            return 0;
        }
        finally { Console.CancelKeyPress -= handler; }
    }
}

/// <summary>Maps authenticated local HTTP requests to native engine operations without exposing filesystem access.</summary>
/// <param name="runtime">The single owner of durable state for this listener.</param>
internal sealed class ExecutionApi(ExecutionRuntime runtime)
{
    private static readonly JsonSerializerSettings JsonSettings = new()
    {
        ContractResolver = new DefaultContractResolver
        {
            NamingStrategy = new CamelCaseNamingStrategy { ProcessDictionaryKeys = false }
        },
        Converters = { new StringEnumConverter() },
        DateTimeZoneHandling = DateTimeZoneHandling.Utc
    };

    /// <summary>Dispatches management routes after transport authorization and returns structured errors on every failure.</summary>
    internal async Task<bool> Respond(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var segments = request.Url!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || segments[1] != "api") return false;
        try
        {
            var route = segments.Skip(2).ToArray();
            object result;
            if (request.HttpMethod == "GET")
            {
                var skip = Page(request, "skip", 0, int.MaxValue);
                var take = Page(request, "take", 50, 200);
                result = route switch
                {
                    ["health"] => new { storage = "SQLite", allowProcess = runtime.AllowProcess, errorBehaviors = Enum.GetNames<WorkflowErrorHandling>() },
                    ["definitions"] => runtime.Definitions(),
                    ["instances"] => await runtime.Instances(skip, take, request.QueryString["reference"]),
                    ["instances", var id] => await runtime.Snapshot(id),
                    [var kind] when kind is "events" or "subscriptions" or "scheduled-commands" => await runtime.Records(kind, skip, take),
                    _ => throw new KeyNotFoundException("API route not found.")
                };
            }
            else if (request.HttpMethod == "POST")
            {
                var origin = request.Headers["Origin"];
                if (request.Headers["X-WorkflowCli"] != "1" ||
                    (origin is not null && origin != request.Url.GetLeftPart(UriPartial.Authority)) ||
                    request.Headers["Sec-Fetch-Site"] is "cross-site")
                {
                    await Write(context.Response, 403, new { error = "Local mutations require X-WorkflowCli: 1 and a same-origin request." }, cancellationToken);
                    return true;
                }
                if (request.ContentType?.Split(';')[0].Trim() != "application/json")
                    throw new ArgumentException("Use Content-Type: application/json.");
                var body = await ReadBody(request, cancellationToken);
                result = route switch
                {
                    ["definitions"] => runtime.Register(body),
                    ["instances"] => await runtime.Start(body),
                    ["instances", var id, var action] when action is "suspend" or "resume" or "retry" or "terminate" => await runtime.Change(id, action),
                    ["events"] => await runtime.Publish(body),
                    _ => throw new KeyNotFoundException("API route not found.")
                };
            }
            else
            {
                await Write(context.Response, 405, new { error = "Only GET and POST are supported." }, cancellationToken);
                return true;
            }
            await Write(context.Response, 200, result, cancellationToken);
        }
        catch (Exception error) when (error is ArgumentException or JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            var status = error is KeyNotFoundException ? 404 : error is InvalidOperationException ? 409 : 400;
            Console.Error.WriteLine($"Management request rejected ({status}): {error.Message}");
            await Write(context.Response, status, new { error = error.Message }, cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException and not HttpListenerException and not IOException and not OutOfMemoryException and not StackOverflowException)
        {
            Console.Error.WriteLine($"Management request failed: {error}");
            await Write(context.Response, 500, new { error = "Management operation failed. See server stderr for details." }, cancellationToken);
        }
        return true;
    }

    /// <summary>Bounds list queries and rejects malformed paging instead of silently substituting defaults.</summary>
    private static int Page(HttpListenerRequest request, string key, int fallback, int maximum)
    {
        if (request.QueryString[key] is not { } raw) return fallback;
        if (!int.TryParse(raw, out var value) || value < (key == "take" ? 1 : 0) || value > maximum)
            throw new ArgumentException($"Invalid {key} value.");
        return value;
    }

    /// <summary>Limits streamed JSON payloads even when clients use chunked transfer encoding.</summary>
    private static async Task<JObject> ReadBody(HttpListenerRequest request, CancellationToken cancellationToken)
    {
        const int limit = 16 * 1024 * 1024;
        if (request.ContentLength64 > limit) throw new ArgumentException("Request exceeds 16 MiB.");
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await request.InputStream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (bytes.Length + read > limit) throw new ArgumentException("Request exceeds 16 MiB.");
            await bytes.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return JObject.Parse(Encoding.UTF8.GetString(bytes.ToArray()), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
    }

    /// <summary>Serializes native snapshots consistently for both the dashboard and agent-facing CLI.</summary>
    private static async Task Write(HttpListenerResponse response, int status, object value, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, JsonSettings));
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, cancellationToken);
    }
}
