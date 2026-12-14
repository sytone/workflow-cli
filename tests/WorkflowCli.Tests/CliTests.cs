using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WorkflowCli;

namespace WorkflowCli.Tests;

public sealed class CliTests
{
    private static async Task<(int ExitCode, string Output, string Error)> Run(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(typeof(WorkflowData).Assembly.Location);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout, await stderr);
    }

    private static string Example(string name) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples", name));

    [Fact]
    public async Task RunsWorkflowWithInputsAndOutputs()
    {
        var result = await Run("run", Example("hello.json"), "--data", Example("hello-data.json"));
        Assert.True(result.ExitCode == 0, result.Error);
        using var data = JsonDocument.Parse(result.Output);
        Assert.Equal("Hello, BotNexus", data.RootElement.GetProperty("greeting").GetString());
        Assert.Contains("Hello, BotNexus", result.Error);
    }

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

    [Fact]
    public async Task ReportsInvalidDefinition()
    {
        var result = await Run("validate", Example("hello-data.json"));
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Error:", result.Error);
    }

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

    [Fact]
    public async Task RunsPackagedProcessExample()
    {
        var result = await Run("run", Example("dotnet-version.json"), "--allow-process");
        Assert.True(result.ExitCode == 0, result.Error);
        using var data = JsonDocument.Parse(result.Output);
        Assert.False(string.IsNullOrWhiteSpace(data.RootElement.GetProperty("version").GetString()));
    }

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
}
