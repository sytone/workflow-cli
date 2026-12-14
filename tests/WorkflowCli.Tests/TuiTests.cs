using System.Text.Json;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using WorkflowCli;

namespace WorkflowCli.Tests;

/// <summary>Covers workflow inspection and the isolated child runner used by the terminal interface.</summary>
public sealed class TuiTests
{
    /// <summary>Resolves example files independently of the test process working directory.</summary>
    private static string Example(string name) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples", name));

    /// <summary>Checks the preview exposes bindings and nested branches before a workflow is run.</summary>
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
        Assert.Contains("NextStepId:", preview);
        Assert.Contains("Inputs:", preview);
        Assert.Contains("Outputs:", preview);
        Assert.Contains("Full definition:", preview);
    }

    /// <summary>Checks every library step uses the same discovered description in the workflow preview.</summary>
    [Fact]
    public void PreviewUsesDiscoveredStepDescriptions()
    {
        var entries = JArray.Parse(XElement.Parse(DiagramLibrary.Generate()).Value);
        foreach (var entry in entries)
        {
            var shape = XDocument.Parse((string)entry["xml"]!).Descendants("object").Single();
            var stepType = (string)shape.Attribute("workflowType")!;
            var description = (string)shape.Attribute("workflowDescription")!;
            var workflow = new JObject
            {
                ["Id"] = "Review",
                ["Version"] = 1,
                ["Steps"] = new JArray(new JObject { ["Id"] = "Step", ["StepType"] = stepType })
            };
            Assert.Contains(description, WorkflowPreview.Describe(workflow.ToString()));
        }
    }

    /// <summary>Ensures similarly named unknown types do not receive a known step's description.</summary>
    [Fact]
    public void PreviewDoesNotDescribeUnknownTypesByShortName()
    {
        var library = JArray.Parse(XElement.Parse(DiagramLibrary.Generate()).Value);
        var log = library.Select(entry => XDocument.Parse((string)entry["xml"]!).Descendants("object").Single())
            .Single(shape => (string?)shape.Attribute("workflowType") == "WorkflowCli.Steps.Log, WorkflowCli");
        var preview = WorkflowPreview.Describe("""
            {"Id":"Review","Version":1,"Steps":[{"Id":"Other","StepType":"WorkflowCli.Steps.Other.Log, WorkflowCli"}]}
            """);
        Assert.DoesNotContain((string)log.Attribute("workflowDescription")!, preview);
    }

    /// <summary>Ensures an empty definition cannot be presented as a valid workflow preview.</summary>
    [Fact]
    public void PreviewRejectsMissingSteps()
    {
        Assert.Throws<ArgumentException>(() => WorkflowPreview.Describe("""{"Id":"NoSteps"}"""));
    }

    /// <summary>Verifies the TUI child runner captures the CLI's JSON result and diagnostic stream.</summary>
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

    /// <summary>Checks child process errors remain visible to the terminal interface.</summary>
    [Fact]
    public async Task TuiRunnerReportsFailure()
    {
        var result = await WorkflowCommand.RunAsync(["run", Example("hello-data.json")], CancellationToken.None);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Error:", result.Error);
    }

    /// <summary>Ensures cancellation stops a child workflow rather than leaving a long-running process behind.</summary>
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

    /// <summary>Checks that terminal initialization is refused when the process has redirected streams.</summary>
    [Fact]
    public async Task TuiRejectsRedirectedTerminal()
    {
        var result = await WorkflowCommand.RunAsync(["tui"], CancellationToken.None);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("interactive terminal", result.Error);
    }

    /// <summary>Ensures invalid TUI options are reported before attempting interactive terminal setup.</summary>
    [Fact]
    public async Task TuiArgumentsAreValidatedBeforeTerminalInitialization()
    {
        var result = await WorkflowCommand.RunAsync(["tui", "--timeout", "0"], CancellationToken.None);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--timeout", result.Error);
    }
}
