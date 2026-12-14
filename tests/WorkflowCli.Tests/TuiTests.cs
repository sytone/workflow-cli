using System.Text.Json;
using WorkflowCli;

namespace WorkflowCli.Tests;

public sealed class TuiTests
{
    private static string Example(string name) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples", name));

    [Fact]
    public void PreviewShowsBindingsTransitionsAndNestedBranches()
    {
        var preview = WorkflowPreview.Describe("""
            {"Id":"Review","Version":1,"Steps":[
              {"Id":"IfReady","StepType":"WorkflowCore.Primitives.If, WorkflowCore",
               "Inputs":{"Condition":"data[\"ready\"]"},"NextStepId":"Done",
               "Do":[[{"Id":"Check","StepType":"WorkflowCli.Steps.AssertEqual, WorkflowCli",
                       "Inputs":{"Actual":"data[\"actual\"]","Expected":"\"ok\""},
                       "Outputs":{"value":"step.Actual"}}]]},
              {"Id":"Done","StepType":"WorkflowCli.Steps.Log, WorkflowCli"}
            ]}
            """);

        Assert.Contains("Workflow: Review", preview);
        Assert.Contains("IfReady: WorkflowCore.Primitives.If", preview);
        Assert.Contains("Branch 1:", preview);
        Assert.Contains("Check: WorkflowCli.Steps.AssertEqual", preview);
        Assert.Contains("Fail if values differ.", preview);
        Assert.Contains("NextStepId:", preview);
        Assert.Contains("Inputs:", preview);
        Assert.Contains("Outputs:", preview);
        Assert.Contains("Full definition:", preview);
    }

    [Fact]
    public void PreviewRejectsMissingSteps()
    {
        Assert.Throws<ArgumentException>(() => WorkflowPreview.Describe("""{"Id":"NoSteps"}"""));
    }

    [Fact]
    public async Task TuiRunnerUsesExistingCliAndCapturesOutput()
    {
        var result = await WorkflowCommand.RunAsync(
            ["run", Example("hello.json"), "--data", Example("hello-data.json")], CancellationToken.None);
        Assert.Equal(0, result.ExitCode);
        using var data = JsonDocument.Parse(result.Output);
        Assert.Equal("Hello, BotNexus", data.RootElement.GetProperty("greeting").GetString());
        Assert.Contains("Hello, BotNexus", result.Error);
    }

    [Fact]
    public async Task TuiRunnerReportsFailure()
    {
        var result = await WorkflowCommand.RunAsync(["run", Example("hello-data.json")], CancellationToken.None);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Error:", result.Error);
    }

    [Fact]
    public async Task TuiRunnerCanBeCancelled()
    {
        var path = Path.Combine(Path.GetTempPath(), $"workflow-cli-test-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                {"Id":"Delay","Version":1,"Steps":[{"Id":"Wait","StepType":"WorkflowCore.Primitives.Delay, WorkflowCore","Inputs":{"Period":"TimeSpan.FromSeconds(30)"}}]}
                """);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                WorkflowCommand.RunAsync(["run", path], cancel.Token));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task TuiRejectsRedirectedTerminal()
    {
        var result = await WorkflowCommand.RunAsync(["tui"], CancellationToken.None);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("interactive terminal", result.Error);
    }

    [Fact]
    public async Task TuiArgumentsAreValidatedBeforeTerminalInitialization()
    {
        var result = await WorkflowCommand.RunAsync(["tui", "--timeout", "0"], CancellationToken.None);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--timeout", result.Error);
    }
}
