using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WorkflowCli.Commands;

/// <summary>Provides machine-readable execution management without opening the browser dashboard.</summary>
public sealed class InstanceCommand : ICliCommand
{
    /// <summary>Gets the root management verb discovered by the CLI.</summary>
    public string Name => "instance";
    /// <summary>Gets the supported operation and common server selection syntax.</summary>
    public string Usage => "workflow-cli instance <start file.json|list|status id|suspend id|resume id|retry id|terminate id|definitions|events|subscriptions|schedule|publish> --server <url> [--data file.json] [--reference text] [--name event] [--key key] [--at ISO-8601] [--skip n] [--take n]";
    /// <summary>Places instance management beside durable hosting in generated help.</summary>
    public int HelpOrder => 7;

    /// <summary>Reads local submission files, calls the protected API and writes only JSON to standard output.</summary>
    public async Task<int> ExecuteAsync(string[] args)
    {
        if (args.Length == 0) throw new ArgumentException(Usage);
        var operation = args[0];
        var allowed = operation switch
        {
            "start" => new[] { "--server", "--data", "--reference" },
            "list" => ["--server", "--skip", "--take", "--reference"],
            "events" or "subscriptions" or "schedule" => ["--server", "--skip", "--take"],
            "publish" => ["--server", "--data", "--name", "--key", "--at"],
            "status" or "suspend" or "resume" or "retry" or "terminate" or "definitions" => ["--server"],
            _ => throw new ArgumentException(Usage)
        };
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        string? argument = null;
        for (var index = 1; index < args.Length; index++)
        {
            if (args[index].StartsWith("--", StringComparison.Ordinal))
            {
                var name = args[index];
                if (!allowed.Contains(name) || index + 1 == args.Length || !options.TryAdd(name, args[++index]))
                    throw new ArgumentException($"Unknown, duplicate or incomplete option: {name}");
            }
            else if (argument is null) argument = args[index];
            else throw new ArgumentException("Only one positional file or instance ID is supported.");
        }
        var needsArgument = operation is "start" or "status" or "suspend" or "resume" or "retry" or "terminate";
        if (needsArgument != (argument is not null)) throw new ArgumentException(Usage);
        if (!options.TryGetValue("--server", out var address) || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.EndsWith('/') || uri.AbsolutePath == "/")
            throw new ArgumentException("--server must be the private http://127.0.0.1:<port>/<token>/ URL printed by the server.");
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        using var client = new HttpClient(handler) { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Add("X-WorkflowCli", "1");
        JToken result;
        if (operation == "start")
        {
            var source = JObject.Parse(await File.ReadAllTextAsync(argument!));
            var data = options.TryGetValue("--data", out var file) ? JObject.Parse(await File.ReadAllTextAsync(file)) : new JObject();
            var definition = await Send(client, "definitions", source);
            var reference = options.GetValueOrDefault("--reference") ?? $"cli-{Guid.NewGuid():N}";
            if (string.IsNullOrWhiteSpace(reference)) throw new ArgumentException("--reference must be nonempty.");
            try
            {
                result = await Send(client, "instances", new JObject
                {
                    ["definitionId"] = definition["id"], ["version"] = definition["version"],
                    ["data"] = data, ["reference"] = reference
                });
            }
            catch (Exception error) when (error is HttpRequestException { StatusCode: null } or OperationCanceledException or JsonException)
            {
                throw new HttpRequestException($"Submission outcome is unknown. Reference: {JsonConvert.SerializeObject(reference)}. " +
                    $"Reconcile with instance list --reference before resubmitting. {error.Message}", error);
            }
        }
        else if (operation == "publish")
        {
            if (!options.ContainsKey("--name") || !options.ContainsKey("--key"))
                throw new ArgumentException("publish requires --name and --key.");
            result = await Send(client, "events", new JObject
            {
                ["name"] = options["--name"], ["key"] = options["--key"],
                ["data"] = options.TryGetValue("--data", out var file) ? JToken.Parse(await File.ReadAllTextAsync(file)) : null,
                ["effectiveDate"] = options.TryGetValue("--at", out var at) ? at : null
            });
        }
        else if (operation is "suspend" or "resume" or "retry" or "terminate")
            result = await Send(client, $"instances/{Uri.EscapeDataString(argument!)}/{operation}", new JObject());
        else
        {
            var path = operation switch
            {
                "status" => $"instances/{Uri.EscapeDataString(argument!)}",
                "list" => "instances",
                "schedule" => "scheduled-commands",
                _ => operation
            };
            var query = string.Join("&", options.Where(item => item.Key is "--skip" or "--take" or "--reference")
                .Select(item => $"{item.Key[2..]}={Uri.EscapeDataString(item.Value)}"));
            result = await Send(client, path + (query.Length == 0 ? "" : $"?{query}"));
        }
        Console.WriteLine(result.ToString(Formatting.Indented));
        return 0;
    }

    /// <summary>Refuses redirects and reports explicit status/body errors rather than assuming a request succeeded.</summary>
    private static async Task<JToken> Send(HttpClient client, string path, JObject? body = null)
    {
        using var content = body is null ? null : new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
        using var response = body is null ? await client.GetAsync($"api/{path}") : await client.PostAsync($"api/{path}", content);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Server returned {(int)response.StatusCode} ({response.StatusCode}): {text}", null, response.StatusCode);
        return JToken.Parse(text);
    }
}
