using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using WorkflowCli;
using WorkflowCli.Commands;

namespace WorkflowCli.Tests;

/// <summary>Exercises the packaged CLI boundary so command parsing and workflow behavior remain compatible.</summary>
public sealed class CliTests
{
    private static readonly IReadOnlyDictionary<string, string> NoEnvironment = new Dictionary<string, string>();

    /// <summary>Runs a CLI process with captured streams so tests can assert real exit and output behavior.</summary>
    private static Task<(int ExitCode, string Output, string Error)> Run(params string[] args) => RunWithEnvironment(NoEnvironment, args);

    /// <summary>Runs a CLI process with extra environment variables, as a host passes per-run endpoints and tokens.</summary>
    private static async Task<(int ExitCode, string Output, string Error)> RunWithEnvironment(
        IReadOnlyDictionary<string, string> environment, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var (name, value) in environment)
            start.Environment[name] = value;
        start.ArgumentList.Add(typeof(WorkflowData).Assembly.Location);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await stdout, await stderr);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    /// <summary>Resolves an example from the test output directory so tests do not depend on the working directory.</summary>
    private static string Example(string name) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples", name));

    /// <summary>Checks discovered commands appear in generated help without a separate registration list.</summary>
    [Fact]
    public async Task HelpIncludesDiscoveredCommandUsage()
    {
        var commands = typeof(Cli).Assembly.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && typeof(ICliCommand).IsAssignableFrom(type))
            .Select(type => Assert.IsAssignableFrom<ICliCommand>(Activator.CreateInstance(type))).ToArray();
        Assert.Equal(commands.Length, commands.Select(command => command.Name).Distinct(StringComparer.Ordinal).Count());

        var result = await Run("--help");
        Assert.Equal(0, result.ExitCode);
        foreach (var command in commands.Where(command => command.Usage is not null))
            Assert.Contains(command.Usage!, result.Output);
        Assert.Equal(result.Output, (await Run("help", "ignored")).Output);
    }

    /// <summary>Verifies the editor serves the current catalog and requested workflow only at its private local URL.</summary>
    [Fact]
    public async Task EditorServesReflectedStepsAndWorkflow()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(typeof(WorkflowData).Assembly.Location);
        foreach (var argument in new[] { "editor", Example("hello.json"), "--no-browser" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.StartsWith("Editor: http://127.0.0.1:", line);
            var address = new Uri(line!["Editor: ".Length..]);
            using var client = new HttpClient { BaseAddress = address };
            using var catalog = JsonDocument.Parse(await client.GetStringAsync("api/catalog", timeout.Token));
            var entries = catalog.RootElement.GetProperty("steps").EnumerateArray().ToArray();
            Assert.Equal(
                typeof(WorkflowData).GetProperties().Select(property => property.Name).Order(StringComparer.Ordinal),
                catalog.RootElement.GetProperty("dataProperties").EnumerateArray()
                    .Select(property => property.GetString()!).Order(StringComparer.Ordinal));
            var shapes = JArray.Parse(XElement.Parse(DiagramLibrary.Generate()).Value)
                .Select(entry => XDocument.Parse((string)entry["xml"]!).Descendants("object").Single())
                .ToArray();
            Assert.Equal(shapes.Length, entries.Length);
            Assert.Equal("if", entries.Single(item => item.GetProperty("type").GetString() == "WorkflowCore.Primitives.If, WorkflowCore").GetProperty("controlFlow").GetString());
            Assert.Equal("sequence", entries.Single(item => item.GetProperty("type").GetString() == "WorkflowCore.Primitives.Sequence, WorkflowCore").GetProperty("controlFlow").GetString());
            Assert.Equal("while", entries.Single(item => item.GetProperty("type").GetString() == "WorkflowCore.Primitives.While, WorkflowCore").GetProperty("controlFlow").GetString());
            Assert.Equal("foreach", entries.Single(item => item.GetProperty("type").GetString() == "WorkflowCore.Primitives.Foreach, WorkflowCore").GetProperty("controlFlow").GetString());
            var decision = entries.Single(item => item.GetProperty("type").GetString() == "WorkflowCore.Primitives.Decide, WorkflowCore");
            Assert.Equal("Decide", decision.GetProperty("label").GetString());
            Assert.Equal("decide", decision.GetProperty("controlFlow").GetString());
            Assert.False(decision.GetProperty("supportsBranches").GetBoolean());
            var ifElse = entries.Single(item => item.GetProperty("type").GetString() == "WorkflowCli.Steps.IfElse, WorkflowCli");
            Assert.Equal("If / else", ifElse.GetProperty("label").GetString());
            Assert.Equal("decision", ifElse.GetProperty("controlFlow").GetString());
            Assert.False(ifElse.GetProperty("supportsBranches").GetBoolean());
            Assert.True(ifElse.GetProperty("inputs").TryGetProperty("Expression", out _));
            Assert.True(entries.Single(item => item.GetProperty("type").GetString() == "WorkflowCli.Steps.RunPowerShell, WorkflowCli")
                .GetProperty("inputs").TryGetProperty("ParametersJson", out _));
            foreach (var shape in shapes)
            {
                var type = (string)shape.Attribute("workflowType")!;
                var entry = Assert.Single(entries, item => item.GetProperty("type").GetString() == type);
                Assert.Equal((string?)shape.Attribute("workflowDescription"), entry.GetProperty("description").GetString());
                Assert.True(JToken.DeepEquals(
                    JObject.Parse((string)shape.Attribute("workflowInputMetadata")!),
                    JObject.Parse(entry.GetProperty("inputs").GetRawText())));
                Assert.True(JToken.DeepEquals(
                    JObject.Parse((string)shape.Attribute("workflowOutputMetadata")!),
                    JObject.Parse(entry.GetProperty("outputs").GetRawText())));
                Assert.Equal(shape.Attribute("workflowBranches") is not null,
                    entry.GetProperty("supportsBranches").GetBoolean());
            }
            using var workflow = JsonDocument.Parse(await client.GetStringAsync("api/workflow", timeout.Token));
            using var definition = JsonDocument.Parse(workflow.RootElement.GetProperty("workflowJson").GetString()!);
            Assert.Equal("HelloPrototype", definition.RootElement.GetProperty("Id").GetString());
            Assert.Equal(await File.ReadAllTextAsync(Example("hello.json"), timeout.Token),
                workflow.RootElement.GetProperty("workflowJson").GetString());
            Assert.Equal("hello.json", workflow.RootElement.GetProperty("fileName").GetString());
            var html = await client.GetStringAsync("", timeout.Token);
            Assert.Contains("<html", html, StringComparison.OrdinalIgnoreCase);
            var script = System.Text.RegularExpressions.Regex.Match(html, "src=\"(?<path>\\.[^\"]+\\.js)\"");
            Assert.True(script.Success, "The packaged editor did not reference a relative JavaScript bundle.");
            Assert.NotEmpty(await client.GetStringAsync(script.Groups["path"].Value, timeout.Token));
            Assert.Contains("MIT", await client.GetStringAsync("THIRD-PARTY-NOTICES.txt", timeout.Token));
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri(address, "/api/catalog"), timeout.Token)).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("api/catalog", null, timeout.Token)).StatusCode);
            using var spoofed = new HttpRequestMessage(HttpMethod.Get, new Uri(address, "api/catalog"));
            spoofed.Headers.Host = "example.invalid";
            Assert.False((await client.SendAsync(spoofed, timeout.Token)).IsSuccessStatusCode);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    /// <summary>Rejects missing input files before starting the editor service.</summary>
    [Fact]
    public async Task EditorReportsMissingWorkflow()
    {
        var result = await Run("editor", Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json"), "--no-browser");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Error:", result.Error);
    }

    /// <summary>Checks root commands and malformed arguments retain their established exit and error behavior.</summary>
    [Fact]
    public async Task RootDispatchPreservesArgumentValidation()
    {
        var steps = await Run("steps");
        Assert.Equal(0, steps.ExitCode);
        Assert.Contains("Concat", steps.Output);
        var diagramHelp = await Run("diagram", "--help");
        Assert.Equal(0, diagramHelp.ExitCode);
        Assert.Contains("workflow-cli diagram import", diagramHelp.Output);
        var valid = await Run("validate", Example("hello.json"));
        Assert.Equal(0, valid.ExitCode);
        Assert.Contains("Valid: HelloPrototype", valid.Output);

        foreach (var arguments in new[]
        {
            new[] { "run" }, new[] { "validate" }, new[] { "steps", "extra" }, new[] { "RUN" }
        })
        {
            var result = await Run(arguments);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Error: Usage:", result.Error);
        }
        var extra = await Run("validate", Example("hello.json"), "--data", "data.json");
        Assert.NotEqual(0, extra.ExitCode);
        Assert.Contains("Unknown or incomplete option: --data", extra.Error);
    }

    /// <summary>Verifies expression-bound inputs and outputs flow through a complete workflow run.</summary>
    [Fact]
    public async Task RunsWorkflowWithInputsAndOutputs()
    {
        var result = await Run("run", Example("hello.json"), "--data", Example("hello-data.json"));
        Assert.True(result.ExitCode == 0, result.Error);
        using var data = JsonDocument.Parse(result.Output);
        Assert.Equal("Hello, BotNexus", data.RootElement.GetProperty("greeting").GetString());
        Assert.Contains("Hello, BotNexus", result.Error);
    }

    /// <summary>Confirms If branches are all true paths and Sequence branches are not ordered barriers.</summary>
    [Fact]
    public async Task ControlFlowBranchesMatchEditorExplanations()
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                {"Id":"BranchSemantics","Version":1,"Steps":[
                  {"Id":"true","StepType":"WorkflowCore.Primitives.If, WorkflowCore","Inputs":{"Condition":"true"},"Do":[
                    [{"Id":"true1","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"TRUE_ONE\""}}],
                    [{"Id":"true2","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"TRUE_TWO\""}}]
                  ],"NextStepId":"false"},
                  {"Id":"false","StepType":"WorkflowCore.Primitives.If, WorkflowCore","Inputs":{"Condition":"false"},"Do":[
                    [{"Id":"false1","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"FALSE_ONE\""}}],
                    [{"Id":"false2","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"FALSE_TWO\""}}]
                  ],"NextStepId":"parallel"},
                  {"Id":"parallel","StepType":"WorkflowCore.Primitives.Sequence, WorkflowCore","Do":[
                    [{"Id":"delay","StepType":"WorkflowCore.Primitives.Delay, WorkflowCore","Inputs":{"Period":"TimeSpan.FromSeconds(1)"},"NextStepId":"slow"},
                     {"Id":"slow","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"SLOW_BRANCH\""}}],
                    [{"Id":"fast","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"FAST_BRANCH\""}}]
                  ],"NextStepId":"done"},
                  {"Id":"done","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"JOIN_DONE\""}}
                ]}
                """);
            var result = await Run("run", path);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Contains("TRUE_ONE", result.Error);
            Assert.Contains("TRUE_TWO", result.Error);
            Assert.DoesNotContain("FALSE_ONE", result.Error);
            Assert.DoesNotContain("FALSE_TWO", result.Error);
            Assert.Contains("FAST_BRANCH", result.Error);
            Assert.Contains("SLOW_BRANCH", result.Error);
            Assert.True(result.Error.IndexOf("FAST_BRANCH", StringComparison.Ordinal) < result.Error.IndexOf("SLOW_BRANCH", StringComparison.Ordinal), result.Error);
            Assert.True(result.Error.IndexOf("SLOW_BRANCH", StringComparison.Ordinal) < result.Error.IndexOf("JOIN_DONE", StringComparison.Ordinal), result.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Verifies file steps write and read workflow-provided content using an isolated temporary file.</summary>
    [Fact]
    public async Task ReadsAndWritesFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "output.txt");
            var input = Path.Combine(directory, "data.json");
            await File.WriteAllTextAsync(input, JsonSerializer.Serialize(new { path = file, content = "prototype" }));
            var result = await Run("run", Example("file-roundtrip.json"), "--data", input);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal("prototype", await File.ReadAllTextAsync(file));
            using var data = JsonDocument.Parse(result.Output);
            Assert.Equal("prototype", data.RootElement.GetProperty("readContent").GetString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Ensures malformed workflow definitions return an error instead of appearing valid.</summary>
    [Fact]
    public async Task ReportsInvalidDefinition()
    {
        var result = await Run("validate", Example("hello-data.json"));
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Error:", result.Error);
    }

    /// <summary>Checks that external process execution remains blocked unless explicitly enabled.</summary>
    [Fact]
    public async Task ProcessStepRequiresExplicitOptIn()
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                {"Id":"ProcessTest","Version":1,"Steps":[{"Id":"Run","StepType":"WorkflowCli.Steps.RunProcess, WorkflowCli","Inputs":{"FileName":"\"dotnet\"","Arguments":"\"--version\""},"Outputs":{"version":"step.StandardOutput"}}]}
                """);
            var blocked = await Run("run", path);
            Assert.NotEqual(0, blocked.ExitCode);
            Assert.Contains("--allow-process", blocked.Error);
            var allowed = await Run("run", path, "--allow-process");
            Assert.True(allowed.ExitCode == 0, allowed.Error);
            using var data = JsonDocument.Parse(allowed.Output);
            Assert.False(string.IsNullOrWhiteSpace(data.RootElement.GetProperty("version").GetString()));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Runs the shipped process example to keep its opt-in usage aligned with the CLI.</summary>
    [Fact]
    public async Task RunsPackagedProcessExample()
    {
        var result = await Run("run", Example("dotnet-version.json"), "--allow-process");
        Assert.True(result.ExitCode == 0, result.Error);
        using var data = JsonDocument.Parse(result.Output);
        Assert.False(string.IsNullOrWhiteSpace(data.RootElement.GetProperty("version").GetString()));
    }

    /// <summary>Proves the editor's paired routes select only one path using the saved Decide outcome.</summary>
    [Theory]
    [InlineData("WorkflowCli.Steps.IfElse, WorkflowCli", true, "approved")]
    [InlineData("WorkflowCli.Steps.IfElse, WorkflowCli", false, "rejected")]
    [InlineData("WorkflowCore.Primitives.Decide, WorkflowCore", true, "approved")]
    [InlineData("WorkflowCore.Primitives.Decide, WorkflowCore", false, "rejected")]
    public async Task RunsTrueElseDecision(string stepType, bool condition, string expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-decision-{Guid.NewGuid():N}.json");
        try
        {
            var workflow = JObject.Parse(await File.ReadAllTextAsync(Example("if-else.json")));
            workflow["Steps"]![0]!["StepType"] = stepType;
            workflow["Steps"]![0]!["Inputs"]!["Expression"] = condition ? "true" : "false";
            await File.WriteAllTextAsync(path, workflow.ToString());
            var result = await Run("run", path);
            Assert.True(result.ExitCode == 0, result.Error);
            using var data = JsonDocument.Parse(result.Output);
            Assert.Equal(expected, data.RootElement.GetProperty("result").GetString());
            Assert.Equal(expected, result.Error.Trim());
        }
        finally { File.Delete(path); }
    }

    /// <summary>Proves native Decide supports multiple text outcomes and an explicitly configured default without Boolean coercion.</summary>
    [Theory]
    [InlineData("build", "building")]
    [InlineData("review", "reviewing")]
    [InlineData("something-else", "other")]
    public async Task RunsNativeMultiWayDecision(string outcome, string expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-native-decide-{Guid.NewGuid():N}.json");
        try
        {
            var workflow = JObject.Parse(await File.ReadAllTextAsync(Example("decide.json")));
            workflow["Steps"]![0]!["Inputs"]!["Expression"] = JsonSerializer.Serialize(outcome);
            await File.WriteAllTextAsync(path, workflow.ToString());
            var result = await Run("run", path);
            Assert.True(result.ExitCode == 0, result.Error);
            using var data = JsonDocument.Parse(result.Output);
            Assert.Equal(expected, data.RootElement.GetProperty("result").GetString());
        }
        finally { File.Delete(path); }
    }

    /// <summary>Checks PowerShell remains opt-in and its shipped script maps captured text into workflow data.</summary>
    [Fact]
    public async Task RunsPowerShellExampleOnlyWithOptIn()
    {
        var blocked = await Run("run", Example("powershell.json"));
        Assert.NotEqual(0, blocked.ExitCode);
        Assert.Contains("RunPowerShell requires --allow-process", blocked.Error);
        var allowed = await Run("run", Example("powershell.json"), "--allow-process");
        Assert.True(allowed.ExitCode == 0, allowed.Error);
        using var data = JsonDocument.Parse(allowed.Output);
        Assert.Equal("Hello, BotNexus", data.RootElement.GetProperty("greeting").GetString()!.Trim());
        Assert.Equal(0, data.RootElement.GetProperty("exitCode").GetInt32());
    }

    /// <summary>Runs the showcase against local fixtures and checks that every catalog step is represented.</summary>
    [Fact]
    public async Task RunsComplexShowcaseWithAllCatalogSteps()
    {
        var workflow = JObject.Parse(await File.ReadAllTextAsync(Example("complex-workflow.json")));
        var usedTypes = workflow.Descendants().OfType<JProperty>()
            .Where(property => property.Name == "StepType")
            .Select(property => (string)property.Value!).ToHashSet(StringComparer.Ordinal);
        var catalogTypes = JArray.Parse(XElement.Parse(DiagramLibrary.Generate()).Value)
            .Select(entry => (string)XDocument.Parse((string)entry["xml"]!)
                .Descendants("object").Single().Attribute("workflowType")!);
        Assert.All(catalogTypes, type => Assert.Contains(type, usedTypes));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var input = JObject.Parse(await File.ReadAllTextAsync(Example("complex-data.json")));
            var reportPath = Path.Combine(directory, "report.txt");
            input["inputUrl"] = $"http://127.0.0.1:{port}/complex-source.json";
            input["outputFile"] = reportPath;
            var inputPath = Path.Combine(directory, "data.json");
            await File.WriteAllTextAsync(inputPath, input.ToString());
            var run = Run("run", Example("complex-workflow.json"), "--data", inputPath, "--allow-process", "--timeout", "25");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var accept = listener.AcceptTcpClientAsync(timeout.Token).AsTask();
            if (await Task.WhenAny(run, accept) == run)
                Assert.Fail($"CLI exited before requesting the manifest: {(await run).Error}");
            using var client = await accept;
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.StartsWith("GET /complex-source.json ", await reader.ReadLineAsync(timeout.Token));
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))) { }
            var body = await File.ReadAllBytesAsync(Example("complex-source.json"), timeout.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), timeout.Token);
            await stream.WriteAsync(body, timeout.Token);
            var result = await run;
            Assert.True(result.ExitCode == 0, result.Error);
            using var data = JsonDocument.Parse(result.Output);
            Assert.Equal(200, data.RootElement.GetProperty("httpStatus").GetInt32());
            Assert.Equal(0, data.RootElement.GetProperty("sdkExitCode").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(data.RootElement.GetProperty("sdkVersion").GetString()));
            Assert.Equal("approved", data.RootElement.GetProperty("approval").GetString());
            Assert.Equal("complete", data.RootElement.GetProperty("pendingCheck").GetString());
            Assert.Equal("BotNexus SDLC Factory | READY | approved", await File.ReadAllTextAsync(reportPath));
            Assert.Equal(await File.ReadAllTextAsync(reportPath), data.RootElement.GetProperty("readReport").GetString());
            Assert.Contains("Manifest is ready", result.Error);
            var logLines = result.Error.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var message in new[] { "Parallel preparation completed", "Build", "Test", "Package", "Pending check completed" })
                Assert.Single(logLines, line => line == message);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Exercises JSON extraction and nested conditional execution together with data bindings.</summary>
    [Fact]
    public async Task ExecutesBuiltInConditionalAndJsonSteps()
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                    {"Id":"Branch","Version":1,"Steps":[
                      {"Id":"Extract","StepType":"WorkflowCli.Steps.JsonExtract, WorkflowCli","Inputs":{"Json":"\"{\\\"status\\\":\\\"ready\\\"}\"","Path":"\"status\""},"Outputs":{"status":"step.Result"},"NextStepId":"If"},
                      {"Id":"If","StepType":"WorkflowCore.Primitives.If, WorkflowCore","Inputs":{"Condition":"data[\"status\"] == \"ready\""},"Do":[[
                        {"Id":"Assert","StepType":"WorkflowCli.Steps.AssertEqual, WorkflowCli","Inputs":{"Actual":"data[\"status\"]","Expected":"\"ready\""}}
                      ]],"NextStepId":"Done"},
                      {"Id":"Done","StepType":"WorkflowCli.Steps.SetText, WorkflowCli","Inputs":{"Value":"\"finished\""},"Outputs":{"result":"step.Result"}}
                    ]}
                    """);
            var result = await Run("run", path);
            Assert.True(result.ExitCode == 0, result.Error);
            using var data = JsonDocument.Parse(result.Output);
            Assert.Equal("finished", data.RootElement.GetProperty("result").GetString());
        }
        finally { File.Delete(path); }
    }

    /// <summary>Ensures a failed workflow assertion produces a nonzero process result.</summary>
    [Fact]
    public async Task AssertionFailureReturnsNonzero()
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                    {"Id":"Fail","Version":1,"Steps":[{"Id":"Check","StepType":"WorkflowCli.Steps.AssertEqual, WorkflowCli","Inputs":{"Actual":"\"a\"","Expected":"\"b\""}}]}
                    """);
            var result = await Run("run", path);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Assertion failed", result.Error);
        }
        finally { File.Delete(path); }
    }

    /// <summary>Checks request headers and response handling against an isolated local HTTP server.</summary>
    [Theory]
    [InlineData(200)]
    [InlineData(503)]
    public async Task HttpRequestHandlesSuccessAndFailure(int status)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var path = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}.json");
        try
        {
            var workflow = new
            {
                Id = "Http",
                Version = 1,
                Steps = new[] {
                        new { Id = "Get", StepType = "WorkflowCli.Steps.HttpRequest, WorkflowCli",
                            Inputs = new { Url = $"\"http://127.0.0.1:{port}/\"", Headers = new Dictionary<string, string> { ["X-Workflow-Test"] = "demo" } },
                            Outputs = new { response = "step.Response", status = "step.StatusCode" } }
                    }
            };
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(workflow));
            var run = Run("run", path);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var accept = listener.AcceptTcpClientAsync(timeout.Token).AsTask();
            if (await Task.WhenAny(run, accept) == run)
            {
                var earlyResult = await run;
                Assert.Fail($"CLI exited before making the request: {earlyResult.Error}");
            }
            using var client = await accept;
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var request = new StringBuilder();
            string? line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(timeout.Token)))
                request.AppendLine(line);
            Assert.Contains("X-Workflow-Test: demo", request.ToString(), StringComparison.OrdinalIgnoreCase);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Test\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"), timeout.Token);
            var result = await run;
            if (status != 200)
            {
                Assert.NotEqual(0, result.ExitCode);
                Assert.Contains("503", result.Error);
                return;
            }
            Assert.True(result.ExitCode == 0, result.Error);
            using var data = JsonDocument.Parse(result.Output);
            Assert.Equal("OK", data.RootElement.GetProperty("response").GetString());
            Assert.Equal(200, data.RootElement.GetProperty("status").GetInt32());
        }
        finally { File.Delete(path); }
    }

    /// <summary>Ensures a waiting workflow exits when its configured run deadline expires.</summary>
    [Fact]
    public async Task TimesOutWaitingForWorkflow()
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                    {"Id":"Delay","Version":1,"Steps":[{"Id":"Wait","StepType":"WorkflowCore.Primitives.Delay, WorkflowCore","Inputs":{"Period":"TimeSpan.FromSeconds(30)"}}]}
                    """);
            var result = await Run("run", path, "--timeout", "1");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("timed out", result.Error);
        }
        finally { File.Delete(path); }
    }

    /// <summary>A manifest that defines one host step with required, alternative and object inputs.</summary>
    private const string HostManifest = """
        {"namespace":"acme","steps":[{"name":"deploy","description":"Deploy a build.","inputs":{
          "target":{"type":"string","required":true,"description":"Environment."},
          "notes":{"type":["string","array"]},"options":{"type":"object"}}}]}
        """;

    /// <summary>Writes a manifest and workflow, then runs the CLI with the manifest supplied through --steps.</summary>
    private static Task<(int ExitCode, string Output, string Error)> RunWithHostSteps(
        string workflow, params string[] args) => RunWithManifest(HostManifest, NoEnvironment, workflow, args);

    /// <summary>Runs a workflow against a specific manifest and environment.</summary>
    private static async Task<(int ExitCode, string Output, string Error)> RunWithManifest(
        string manifestText, IReadOnlyDictionary<string, string> environment, string workflow, params string[] args)
    {
        var directory = Directory.CreateTempSubdirectory("workflow-cli-host-");
        try
        {
            var manifest = Path.Combine(directory.FullName, "steps.json");
            var definition = Path.Combine(directory.FullName, "workflow.json");
            await File.WriteAllTextAsync(manifest, manifestText);
            await File.WriteAllTextAsync(definition, workflow);
            return await RunWithEnvironment(environment, [args[0], definition, .. args[1..], "--steps", manifest]);
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>A manifest whose step the CLI invokes over HTTP, with the endpoint and token read from the environment.</summary>
    private const string InvokedManifest = """
        {"namespace":"acme","invoke":{"http":{"url":"{env:ACME_HOST_URL}","headers":{"Authorization":"Bearer {env:ACME_HOST_TOKEN}"},"timeoutSeconds":10}},
         "steps":[{"name":"check","description":"Check a gate.","inputs":{"gate":{"type":"string","required":true}},
           "outputs":{"status":{"type":"string","description":"Outcome."},"count":{"type":"integer"}}}]}
        """;

    /// <summary>
    /// Serves host step calls on a loopback port: each request's headers and JSON body are captured and answered by
    /// <paramref name="respond"/>, which returns the status code and response body.
    /// </summary>
    private static async Task<(int ExitCode, string Output, string Error, List<(string Headers, JObject Body)> Calls)> RunInvoked(
        string workflow, Func<JObject, (int Status, string Body)> respond, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var calls = new List<(string Headers, JObject Body)>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var server = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stop.Token); }
                catch (OperationCanceledException) { return; }
                using (client)
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                    var headers = new StringBuilder();
                    var length = 0;
                    string? line;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(stop.Token)))
                    {
                        headers.AppendLine(line);
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            length = int.Parse(line["Content-Length:".Length..].Trim());
                    }
                    var buffer = new char[length];
                    var read = 0;
                    while (read < length)
                        read += await reader.ReadAsync(buffer.AsMemory(read, length - read), stop.Token);
                    var body = JObject.Parse(new string(buffer));
                    lock (calls)
                        calls.Add((headers.ToString(), body));
                    var (status, text) = respond(body);
                    var bytes = Encoding.UTF8.GetBytes(text);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status} Test\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), stop.Token);
                    await stream.WriteAsync(bytes, stop.Token);
                }
            }
        });
        var env = new Dictionary<string, string>(environment ?? new Dictionary<string, string>())
        {
            ["ACME_HOST_URL"] = $"http://127.0.0.1:{port}/steps"
        };
        env.TryAdd("ACME_HOST_TOKEN", "secret-token");
        var result = await RunWithManifest(InvokedManifest, env, workflow, "run");
        stop.Cancel();
        await server;
        return (result.ExitCode, result.Output, result.Error, calls);
    }

    /// <summary>An invoked step's outputs are available to the rest of the run, so a decision can route on them.</summary>
    [Fact]
    public async Task InvokedHostStepOutputsDriveLaterDecisions()
    {
        var result = await RunInvoked("""
            {"Id":"Host","Version":1,"Steps":[
              {"Id":"gate","StepType":"acme/check","Inputs":{"gate":"{build}"},"NextStepId":"Route"},
              {"Id":"Route","StepType":"WorkflowCore.Primitives.If, WorkflowCore","Inputs":{"Condition":"Convert.ToString(data[\"gate.status\"]) == \"open\" && Convert.ToInt32(data[\"gate.count\"]) == 2"},"Do":[[
                {"Id":"Mark","StepType":"WorkflowCli.Steps.SetText, WorkflowCli","Inputs":{"Value":"\"shipped\""},"Outputs":{"result":"step.Result"}}]]}]}
            """, body => (200, """{"outputs":{"status":"open","count":2}}"""));
        Assert.True(result.ExitCode == 0, result.Error);
        var call = Assert.Single(result.Calls);
        Assert.Contains("Authorization: Bearer secret-token", call.Headers, StringComparison.OrdinalIgnoreCase);
        Assert.True(JToken.DeepEquals(JObject.Parse("""{"id":"gate","type":"acme/check","inputs":{"gate":"{build}"}}"""), call.Body));
        var data = JObject.Parse(result.Output);
        Assert.Equal("open", (string?)data["gate.status"]);
        Assert.Equal(2, (int?)data["gate.count"]);
        Assert.Equal("shipped", (string?)data["result"]);
        Assert.True((bool?)data["hostSteps"]![0]!["invoked"]);
    }

    /// <summary>Host failures, undeclared or mistyped outputs and a missing environment variable fail the run.</summary>
    [Theory]
    [InlineData(500, """{"error":"boom"}""", "HTTP 500")]
    [InlineData(200, """{"outputs":{"other":1}}""", "undeclared output 'other'")]
    [InlineData(200, """{"outputs":{"count":"two"}}""", "must be integer")]
    public async Task InvokedHostStepFailuresFailTheRun(int status, string response, string message)
    {
        var result = await RunInvoked(
            """{"Id":"Host","Version":1,"Steps":[{"Id":"gate","StepType":"acme/check","Inputs":{"gate":"a"}}]}""",
            _ => (status, response));
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Error);
    }

    /// <summary>A missing endpoint variable fails before any call instead of posting to a partial URL.</summary>
    [Fact]
    public async Task InvokedHostStepNeedsItsEnvironment()
    {
        var result = await RunWithManifest(InvokedManifest, NoEnvironment,
            """{"Id":"Host","Version":1,"Steps":[{"Id":"gate","StepType":"acme/check","Inputs":{"gate":"a"}}]}""", "run");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("needs environment variable ACME_HOST_URL", result.Error);
    }

    /// <summary>Malformed invoke blocks and outputs without an invoke block are rejected when the manifest loads.</summary>
    [Theory]
    [InlineData("""{"namespace":"acme","invoke":{"process":{}},"steps":[]}""", "exactly one 'http' object")]
    [InlineData("""{"namespace":"acme","invoke":{"http":{"url":"x","timeoutSeconds":0}},"steps":[]}""", "from 1 through 3600")]
    [InlineData("""{"namespace":"acme","steps":[{"name":"a","description":"d","outputs":{"s":{"type":"string"}}}]}""", "needs an invoke block")]
    public async Task InvokeBlocksAreValidated(string manifest, string message)
    {
        var result = await RunWithManifest(manifest, NoEnvironment, """{"Id":"Host","Version":1,"Steps":[]}""", "validate");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Error);
    }

    /// <summary>Host steps are recorded in execution order with their literal inputs and never executed by the CLI.</summary>
    [Fact]
    public async Task HostStepsAreRecordedInOrderWithLiteralInputs()
    {
        var result = await RunWithHostSteps("""
            {"Id":"Host","Version":1,"Steps":[
              {"Id":"Gate","StepType":"WorkflowCore.Primitives.If, WorkflowCore","Inputs":{"Condition":"true"},"Do":[[
                {"Id":"dev","StepType":"acme/deploy","Inputs":{"target":"dev","notes":["{build}","two"],"options":{"StepType":"data"}},"NextStepId":"prod"},
                {"Id":"prod","StepType":"acme/deploy","Inputs":{"target":"prod"}}]]}]}
            """, "run");
        Assert.True(result.ExitCode == 0, result.Error);
        var requests = JObject.Parse(result.Output)["hostSteps"]!;
        Assert.Equal(["dev", "prod"], requests.Select(request => (string)request["id"]!));
        Assert.Equal("acme/deploy", (string)requests[0]!["type"]!);
        Assert.True(JToken.DeepEquals(
            JObject.Parse("""{"target":"dev","notes":["{build}","two"],"options":{"StepType":"data"}}"""),
            requests[0]!["inputs"]));
    }

    /// <summary>Contract violations fail at load time so a host never receives an invalid request.</summary>
    [Theory]
    [InlineData("""{"target":"dev","extra":1}""", "has no input named 'extra'")]
    [InlineData("""{"notes":"only"}""", "missing required inputs: target")]
    [InlineData("""{"target":3}""", "must be string")]
    public async Task HostStepInputsAreValidatedAgainstTheManifest(string inputs, string message)
    {
        var result = await RunWithHostSteps(
            $$"""{"Id":"Host","Version":1,"Steps":[{"Id":"a","StepType":"acme/deploy","Inputs":{{inputs}}}]}""", "validate");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Error);
    }

    /// <summary>A host step reached twice would duplicate an effect, so the run fails instead.</summary>
    [Fact]
    public async Task HostStepReachedTwiceFailsTheRun()
    {
        var result = await RunWithHostSteps("""
            {"Id":"Host","Version":1,"Steps":[{"Id":"Each","StepType":"WorkflowCore.Primitives.Foreach, WorkflowCore",
              "Inputs":{"Collection":"new[] {1, 2}","RunParallel":"false"},
              "Do":[[{"Id":"deploy","StepType":"acme/deploy","Inputs":{"target":"dev"}}]]}]}
            """, "run");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("reached more than once", result.Error);
    }

    /// <summary>Without the host's manifest, a namespaced step type is reported instead of guessed.</summary>
    [Fact]
    public async Task HostStepRequiresManifest()
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """{"Id":"Host","Version":1,"Steps":[{"Id":"a","StepType":"acme/deploy"}]}""");
            var result = await Run("validate", path);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Pass the host's manifest with --steps", result.Error);
        }
        finally { File.Delete(path); }
    }
}
