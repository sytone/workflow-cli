using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WorkflowCli.Commands;

namespace WorkflowCli;

/// <summary>Starts the locally hosted visual editor without exposing workflow files to a remote service.</summary>
public sealed class EditorCommand : ICliCommand
{
    /// <summary>Gets the root command used to start the visual editor.</summary>
    public string Name => "editor";
    /// <summary>Gets the supported optional workflow and browser launch arguments.</summary>
    public string Usage => "workflow-cli editor [workflow.json] [--no-browser]";
    /// <summary>Places the editor beside the other interactive commands.</summary>
    public int HelpOrder => 5;

    /// <summary>Loads an optional workflow and serves the editor until the user cancels the command.</summary>
    public async Task<int> ExecuteAsync(string[] args)
    {
        string? path = null;
        var noBrowser = false;
        foreach (var arg in args)
        {
            if (arg == "--no-browser" && !noBrowser)
                noBrowser = true;
            else if (arg.StartsWith("--", StringComparison.Ordinal) || path is not null)
                throw new ArgumentException(Usage);
            else
                path = arg;
        }

        string? workflow = null;
        if (path is not null)
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024)
                throw new ArgumentException("Workflow exceeds the maximum allowed size of 16 MiB.");
            workflow = await File.ReadAllTextAsync(path);
            using var document = JsonDocument.Parse(workflow);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Workflow must be a JSON object.");
        }

        var catalog = JsonSerializer.Serialize(new
        {
            dataProperties = typeof(WorkflowData).GetProperties().Select(property => property.Name)
                .Order(StringComparer.Ordinal),
            steps = StepCatalog.Steps.Select(item => new
            {
                type = $"{item.Type.FullName}, {item.Type.Assembly.GetName().Name}",
                label = item.Metadata.Label,
                description = item.Metadata.Description,
                inputs = StepCatalog.PropertyMetadata<DiagramInputAttribute>(item.Type, attribute => attribute.Description),
                outputs = StepCatalog.PropertyMetadata<DiagramOutputAttribute>(item.Type, attribute => attribute.Description),
                supportsBranches = StepCatalog.SupportsBranches(item.Type),
                controlFlow = item.Metadata.ControlFlow
            })
        });
        var initial = JsonSerializer.Serialize(new
        {
            workflowJson = workflow,
            fileName = path is null ? null : Path.GetFileName(path)
        });
        using var server = EditorServer.Start(catalog, initial);
        Console.WriteLine($"Editor: {server.Address}");
        Console.WriteLine("Press Ctrl+C to stop the local editor.");

        if (!noBrowser)
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(server.Address.ToString()) { UseShellExecute = true });
                if (process is null)
                    Console.Error.WriteLine("Could not open a browser. Open the editor URL above manually.");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Console.Error.WriteLine($"Could not open a browser: {ex.Message}. Open the editor URL above manually.");
            }
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            await server.ServeAsync(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
        return 0;
    }
}

/// <summary>Serves embedded editor assets and read-only startup data to a loopback-only capability URL.</summary>
internal sealed class EditorServer : IDisposable
{
    private readonly HttpListener listener;
    private readonly string prefix;
    private readonly byte[] catalog;
    private readonly byte[] workflow;
    private readonly IReadOnlyDictionary<string, string> assets;
    private readonly Func<HttpListenerContext, CancellationToken, Task<bool>>? api;

    /// <summary>Gets the unguessable local address needed to access this editor session.</summary>
    internal Uri Address { get; }

    /// <summary>Captures the listener and startup data for one private editor session.</summary>
    private EditorServer(HttpListener listener, int port, string token, string catalog, string workflow,
        Func<HttpListenerContext, CancellationToken, Task<bool>>? api)
    {
        this.listener = listener;
        prefix = $"/{token}/";
        Address = new Uri($"http://127.0.0.1:{port}{prefix}");
        this.catalog = Encoding.UTF8.GetBytes(catalog);
        this.workflow = Encoding.UTF8.GetBytes(workflow);
        this.api = api;
        assets = typeof(EditorServer).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("WorkflowCli.Editor/", StringComparison.Ordinal))
            .ToDictionary(name => name["WorkflowCli.Editor/".Length..].Replace('\\', '/'), name => name, StringComparer.Ordinal);
        if (!assets.ContainsKey("index.html"))
            throw new InvalidOperationException("The visual editor assets are missing from the CLI build.");
    }

    /// <summary>Starts an ephemeral loopback listener and creates a cryptographically random session path.</summary>
    internal static EditorServer Start(string catalog, string workflow,
        Func<HttpListenerContext, CancellationToken, Task<bool>>? api = null, int port = 0)
    {
        using var reservation = new TcpListener(IPAddress.Loopback, port);
        reservation.Start();
        port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            return new EditorServer(listener, port, RandomNumberGenerator.GetHexString(32), catalog, workflow, api);
        }
        catch
        {
            listener.Close();
            throw;
        }
    }

    /// <summary>Handles requests until cancellation, keeping the server alive for the browser session.</summary>
    internal async Task ServeAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var context = await listener.GetContextAsync().WaitAsync(cancellationToken);
            try
            {
                await RespondAsync(context, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException)
            {
                Console.Error.WriteLine($"Editor request failed: {ex.Message}");
            }
        }
    }

    /// <summary>Restricts requests to the session path and serves only catalog data and embedded files.</summary>
    private async Task RespondAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'";
        try
        {
            if (request.RemoteEndPoint is null || !IPAddress.IsLoopback(request.RemoteEndPoint.Address) ||
                !string.Equals(request.UserHostName, Address.Authority, StringComparison.OrdinalIgnoreCase) ||
                request.Url is null || !request.Url.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                response.StatusCode = 404;
            else if (api is not null && await api(context, cancellationToken))
            {
                // Management routes share the editor's loopback, Host and capability checks.
            }
            else if (request.HttpMethod != "GET")
                response.StatusCode = 405;
            else
            {
                var name = request.Url.AbsolutePath[prefix.Length..];
                byte[]? content = name switch
                {
                    "api/catalog" => catalog,
                    "api/workflow" => workflow,
                    _ => null
                };
                if (content is not null)
                    response.ContentType = "application/json; charset=utf-8";
                else
                {
                    name = name.Length == 0 ? "index.html" : name;
                    if (assets.TryGetValue(name, out var resource))
                    {
                        await using var stream = typeof(EditorServer).Assembly.GetManifestResourceStream(resource)
                            ?? throw new InvalidOperationException($"Missing editor asset '{name}'.");
                        using var buffer = new MemoryStream();
                        await stream.CopyToAsync(buffer, cancellationToken);
                        content = buffer.ToArray();
                        response.ContentType = Path.GetExtension(name) switch
                        {
                            ".html" => "text/html; charset=utf-8",
                            ".js" => "text/javascript; charset=utf-8",
                            ".css" => "text/css; charset=utf-8",
                            ".txt" => "text/plain; charset=utf-8",
                            ".svg" => "image/svg+xml",
                            _ => "application/octet-stream"
                        };
                    }
                }
                if (content is null)
                    response.StatusCode = 404;
                else
                {
                    response.ContentLength64 = content.Length;
                    await response.OutputStream.WriteAsync(content, cancellationToken);
                }
            }
        }
        finally
        {
            response.Close();
        }
    }

    /// <summary>Releases the local listener when the user stops the editor.</summary>
    public void Dispose() => listener.Close();
}
