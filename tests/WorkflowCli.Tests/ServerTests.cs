using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;

namespace WorkflowCli.Tests;

/// <summary>Exercises durable execution through the actual server process, including recovery without source files.</summary>
public sealed partial class ServerTests
{
    /// <summary>Owns one disposable server process and its capability-scoped HTTP client.</summary>
    private sealed class Server : IAsyncDisposable
    {
        /// <summary>Gets the process so crash tests can simulate abrupt host loss.</summary>
        public Process Process { get; }
        /// <summary>Gets an authenticated local client restricted to this server's random URL.</summary>
        public HttpClient Client { get; }
        /// <summary>Gets captured diagnostics without blocking while the server is still running.</summary>
        public Task<string> Errors { get; }
        /// <summary>Gets diagnostics received so far so fault tests can wait for an actual native failure.</summary>
        public string Diagnostics => string.Join(Environment.NewLine, diagnostics);
        private readonly ConcurrentQueue<string> diagnostics;

        /// <summary>Captures a started server and enables the explicit mutation header.</summary>
        private Server(Process process, Uri address, Task<string> errors, ConcurrentQueue<string> diagnostics)
        {
            Process = process;
            Errors = errors;
            this.diagnostics = diagnostics;
            Client = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(15) };
            Client.DefaultRequestHeaders.Add("X-WorkflowCli", "1");
        }

        /// <summary>Starts a server in an isolated state directory and verifies readiness before returning.</summary>
        public static async Task<Server> Start(string directory, bool allowProcess = false, bool isolatedConsole = false,
            IReadOnlyDictionary<string, string>? environment = null)
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(typeof(Cli).Assembly.Location);
            foreach (var argument in new[] { "server", "--state-dir", directory, "--no-browser" })
                start.ArgumentList.Add(argument);
            if (allowProcess) start.ArgumentList.Add("--allow-process");
            if (isolatedConsole) start = ConsoleSignalHarness.StartInfo(typeof(Cli).Assembly.Location, directory);
            if (environment is not null)
                foreach (var item in environment) start.Environment[item.Key] = item.Value;
            var process = Process.Start(start)!;
            var diagnostics = new ConcurrentQueue<string>();
            var errors = CaptureErrors(process.StandardError, diagnostics);
            try
            {
                var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(25));
                Assert.True(line?.StartsWith("Server: http://127.0.0.1:", StringComparison.Ordinal) == true,
                    line ?? (await errors.WaitAsync(TimeSpan.FromSeconds(5))));
                var server = new Server(process, new Uri(line!["Server: ".Length..]), errors, diagnostics);
                Assert.True((await server.Client.GetAsync("api/health")).IsSuccessStatusCode);
                return server;
            }
            catch
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                process.Dispose();
                throw;
            }
        }

        /// <summary>Drains stderr while preserving a bounded test's ability to observe faults before shutdown.</summary>
        private static async Task<string> CaptureErrors(StreamReader reader, ConcurrentQueue<string> diagnostics)
        {
            while (await reader.ReadLineAsync() is { } line) diagnostics.Enqueue(line);
            return string.Join(Environment.NewLine, diagnostics);
        }

        /// <summary>Stops only this test's server and closes its network handles.</summary>
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            if (!Process.HasExited) Process.Kill(entireProcessTree: true);
            await Process.WaitForExitAsync();
            await Errors.WaitAsync(TimeSpan.FromSeconds(5));
            Process.Dispose();
        }
    }

    /// <summary>Posts JSON and retains response bodies when assertions fail.</summary>
    private static async Task<JObject> Post(HttpClient client, string path, object body)
    {
        using var content = new StringContent(Newtonsoft.Json.JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(path, content);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {text}");
        return JObject.Parse(text);
    }

    /// <summary>Polls persisted state with a bounded deadline instead of assuming engine scheduling speed.</summary>
    private static async Task<JObject> WaitFor(HttpClient client, string id, Func<JObject, bool> predicate)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (true)
        {
            var snapshot = JObject.Parse(await client.GetStringAsync($"api/instances/{id}", deadline.Token));
            if (predicate(snapshot)) return snapshot;
            await Task.Delay(100, deadline.Token);
        }
    }

    /// <summary>Retries only explicit busy/state conflicts while native workers briefly hold the instance lock.</summary>
    private static async Task Control(HttpClient client, string id, string action)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var body = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await client.PostAsync($"api/instances/{id}/{action}", body, deadline.Token);
            if (response.StatusCode != HttpStatusCode.Conflict)
            {
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(deadline.Token));
                return;
            }
            await Task.Delay(100, deadline.Token);
        }
    }

    /// <summary>Uses the upstream event primitive to prove subscriptions and delayed delivery survive a server crash.</summary>
    [Fact]
    public async Task RecoversSavedDefinitionsSubscriptionsAndEventsAfterCrash()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-server-{Guid.NewGuid():N}");
        try
        {
            string id;
            await using (var first = await Server.Start(directory))
            {
                var definition = JObject.Parse("""
                    {"Id":"AwaitSignal","Version":1,"Steps":[
                      {"Id":"Wait","StepType":"WorkflowCore.Primitives.WaitFor, WorkflowCore",
                       "Inputs":{"EventName":"\"approval\"","EventKey":"\"build-42\""},
                       "Outputs":{"approval":"step.EventData"},"NextStepId":"Done"},
                      {"Id":"Done","StepType":"WorkflowCli.Steps.SetText, WorkflowCli",
                       "Inputs":{"Value":"\"finished\""},"Outputs":{"result":"step.Result"}}]}
                    """);
                await Post(first.Client, "api/definitions", definition);
                id = (string)(await Post(first.Client, "api/instances", new { definitionId = "AwaitSignal", version = 1, data = new { } }))["id"]!;
                await WaitFor(first.Client, id, snapshot => snapshot["subscriptions"]!.Any());
                await Post(first.Client, "api/events", new { name = "approval", key = "build-42", data = "yes", effectiveDate = DateTime.UtcNow.AddSeconds(3) });
            }
            await using var recovered = await Server.Start(directory);
            var complete = await WaitFor(recovered.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal("finished", (string?)complete["instance"]!["data"]!["result"]);
            Assert.Equal("yes", (string?)complete["instance"]!["data"]!["approval"]);
            Assert.Contains("AwaitSignal", await recovered.Client.GetStringAsync("api/definitions"));
            Assert.Contains("approval", await recovered.Client.GetStringAsync("api/events"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Preserves timers across restart and prevents a second server from owning the same database.</summary>
    [Fact]
    public async Task RecoversTimerAndEnforcesSingleOwner()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-server-{Guid.NewGuid():N}");
        try
        {
            string id;
            await using (var first = await Server.Start(directory))
            {
                await Post(first.Client, "api/definitions", JObject.Parse("""
                    {"Id":"Timer","Version":1,"Steps":[
                    {"Id":"Before","StepType":"WorkflowCli.Steps.WriteFile, WorkflowCli","Inputs":{"Path":"data[\"path\"]","Content":"\"once\"","Append":"true"},"NextStepId":"Sleep"},
                    {"Id":"Sleep","StepType":"WorkflowCore.Primitives.Delay, WorkflowCore","Inputs":{"Period":"TimeSpan.FromSeconds(4)"},"NextStepId":"Done"},
                    {"Id":"Done","StepType":"WorkflowCli.Steps.SetText, WorkflowCli","Inputs":{"Value":"\"awake\""},"Outputs":{"result":"step.Result"}}]}
                    """));
                id = (string)(await Post(first.Client, "api/instances", new { definitionId = "Timer", version = 1, data = new { path = Path.Combine(directory, "completed.txt") } }))["id"]!;
                await WaitFor(first.Client, id, snapshot => snapshot["instance"]!["executionPointers"]!.Any(pointer => pointer["sleepUntil"]?.Type == JTokenType.Date));
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var other = await WorkflowCommand.RunAsync(["server", "--state-dir", directory, "--no-browser"], deadline.Token);
                Assert.NotEqual(0, other.ExitCode);
                Assert.Contains("already", other.Error, StringComparison.OrdinalIgnoreCase);
            }
            await using var recovered = await Server.Start(directory);
            var complete = await WaitFor(recovered.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal("awake", (string?)complete["instance"]!["data"]!["result"]);
            Assert.Equal("once", await File.ReadAllTextAsync(Path.Combine(directory, "completed.txt")));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Uses native suspension/retry semantics and retains failures for operational inspection.</summary>
    [Fact]
    public async Task RetainsErrorsAndRetriesSuspendedInstance()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-server-{Guid.NewGuid():N}");
        var input = Path.Combine(directory, "input.txt");
        try
        {
            await using var server = await Server.Start(directory);
            var definition = JObject.Parse("""
                {"Id":"ReadEventually","Version":1,"DefaultErrorBehavior":"Suspend","Steps":[
                {"Id":"Read","StepType":"WorkflowCli.Steps.ReadFile, WorkflowCli","Inputs":{"Path":"data[\"path\"]"},"Outputs":{"content":"step.Content"}}]}
                """);
            await Post(server.Client, "api/definitions", definition);
            var id = (string)(await Post(server.Client, "api/instances", new { definitionId = "ReadEventually", version = 1, data = new { path = input, BuildID = "DoNotRename" } }))["id"]!;
            var failed = await WaitFor(server.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Suspended" && snapshot["errors"]!.Any());
            Assert.Contains("input.txt", failed["errors"]!.ToString());
            await File.WriteAllTextAsync(input, "recovered");
            await Control(server.Client, id, "retry");
            var complete = await WaitFor(server.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal("recovered", (string?)complete["instance"]!["data"]!["content"]);
            Assert.Equal("DoNotRename", (string?)complete["instance"]!["data"]!["BuildID"]);
            using var invalid = await server.Client.PostAsync($"api/instances/{id}/retry", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Restores an automatic retry deadline and retry count rather than starting a replacement instance.</summary>
    [Fact]
    public async Task RecoversAutomaticRetryAfterCrash()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-server-{Guid.NewGuid():N}");
        var input = Path.Combine(directory, "eventually.txt");
        try
        {
            string id;
            await using (var first = await Server.Start(directory))
            {
                var definition = JObject.Parse("""
                    {"Id":"RetryEventually","Version":1,"DefaultErrorRetryInterval":"00:00:03","Steps":[
                    {"Id":"Read","StepType":"WorkflowCli.Steps.ReadFile, WorkflowCli","Inputs":{"Path":"data[\"path\"]"},"Outputs":{"content":"step.Content"}}]}
                    """);
                await Post(first.Client, "api/definitions", definition);
                id = (string)(await Post(first.Client, "api/instances", new { definitionId = "RetryEventually", version = 1, data = new { path = input } }))["id"]!;
                await WaitFor(first.Client, id, snapshot => snapshot["instance"]!["executionPointers"]!.Any(pointer => (int?)pointer["retryCount"] > 0) && snapshot["errors"]!.Any());
            }
            await File.WriteAllTextAsync(input, "automatic recovery");
            await using var recovered = await Server.Start(directory);
            var complete = await WaitFor(recovered.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal("automatic recovery", (string?)complete["instance"]!["data"]!["content"]);
            Assert.True((int)complete["instance"]!["executionPointers"]![0]!["retryCount"]! > 0);
            Assert.Equal("Retry", (string?)complete["definition"]!["DefaultErrorBehavior"]);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Exercises the machine-facing CLI and native lifecycle transitions against the same dashboard API.</summary>
    [Fact]
    public async Task ManagesInstancesThroughAgentCli()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-server-{Guid.NewGuid():N}");
        try
        {
            await using var server = await Server.Start(directory);
            var file = Path.Combine(directory, "source.json");
            await File.WriteAllTextAsync(file, """
                {"Id":"Managed","Version":1,"Steps":[{"Id":"Delay","StepType":"WorkflowCore.Primitives.Delay, WorkflowCore","Inputs":{"Period":"TimeSpan.FromMinutes(10)"}}]}
                """);
            var started = await WorkflowCommand.RunAsync(["instance", "start", file, "--server", server.Client.BaseAddress!.ToString()], CancellationToken.None);
            Assert.True(started.ExitCode == 0, started.Error);
            var id = (string)JObject.Parse(started.Output)["id"]!;
            var status = await WorkflowCommand.RunAsync(["instance", "status", id, "--server", server.Client.BaseAddress!.ToString()], CancellationToken.None);
            Assert.True(status.ExitCode == 0, status.Error);
            Assert.Equal(id, (string?)JObject.Parse(status.Output)["instance"]!["id"]);
            await WaitFor(server.Client, id, snapshot => snapshot["instance"]!["executionPointers"]!.Any(pointer => pointer["sleepUntil"]?.Type == JTokenType.Date));
            await Control(server.Client, id, "suspend");
            await WaitFor(server.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Suspended");
            await Control(server.Client, id, "resume");
            await Control(server.Client, id, "terminate");
            await WaitFor(server.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Terminated");
            using var invalidPage = await server.Client.GetAsync("api/instances?take=1000");
            Assert.Equal(HttpStatusCode.BadRequest, invalidPage.StatusCode);
            using var unknown = await server.Client.GetAsync($"api/instances/{Guid.NewGuid()}");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            var listed = JObject.Parse(await server.Client.GetStringAsync("api/instances?take=1"));
            Assert.Equal(1, (int)listed["total"]!);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Rejects cross-origin mutation, missing headers and in-place definition changes.</summary>
    [Fact]
    public async Task ProtectsMutationsAndImmutableDefinitionVersions()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-server-{Guid.NewGuid():N}");
        try
        {
            await using var server = await Server.Start(directory);
            var definition = JObject.Parse("""{"Id":"Immutable","Version":1,"Steps":[{"Id":"a","StepType":"WorkflowCli.Steps.Log, WorkflowCli"}]}""");
            await Post(server.Client, "api/definitions", definition);
            await Post(server.Client, "api/definitions", definition);
            definition["Description"] = "changed";
            using var conflict = await server.Client.PostAsync("api/definitions", new StringContent(definition.ToString(), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            definition["Version"] = 2;
            await Post(server.Client, "api/definitions", definition);
            var saved = JArray.Parse(await server.Client.GetStringAsync("api/definitions"));
            Assert.Equal(2, saved.Count);
            Assert.Null(saved[0]!["definition"]!["Description"]);
            server.Client.DefaultRequestHeaders.Remove("X-WorkflowCli");
            using var missing = await server.Client.PostAsync("api/events", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            server.Client.DefaultRequestHeaders.Add("X-WorkflowCli", "1");
            server.Client.DefaultRequestHeaders.Add("Origin", "https://example.invalid");
            using var origin = await server.Client.PostAsync("api/events", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, origin.StatusCode);
            using var wrongPath = await server.Client.GetAsync(new Uri(server.Client.BaseAddress!, "/api/instances"));
            Assert.Equal(HttpStatusCode.NotFound, wrongPath.StatusCode);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
}
