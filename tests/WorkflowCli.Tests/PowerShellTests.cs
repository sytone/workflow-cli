using System.Text.Json;
using WorkflowCli.Steps;
using WorkflowCore.Models;

namespace WorkflowCli.Tests;

/// <summary>Exercises the dedicated PowerShell wrapper's quoting, failures and execution limits.</summary>
public sealed class PowerShellTests
{
    /// <summary>Uses the shared opt-in policy for local script execution tests.</summary>
    private static RunPowerShell CreateStep() => new(new RunSettings(true, CancellationToken.None));

    /// <summary>Ensures parameter data is never interpolated into executable PowerShell source.</summary>
    [Fact]
    public async Task PreservesQuotedAndStructuredParameterData()
    {
        const string text = "O'Brien \"quoted\"; $(throw 'injected')\nline two \u03bb";
        var step = CreateStep();
        step.Script = "param($Text, $Enabled, $Items) @{Text=$Text; Enabled=$Enabled; Items=$Items} | ConvertTo-Json -Compress";
        step.ScriptPath = " ";
        step.ParametersJson = JsonSerializer.Serialize(new { Text = text, Enabled = true, Items = new[] { "one", "two" } });
        await step.RunAsync(new StepExecutionContext());
        using var output = JsonDocument.Parse(step.StandardOutput);
        Assert.Equal(text, output.RootElement.GetProperty("Text").GetString());
        Assert.True(output.RootElement.GetProperty("Enabled").GetBoolean());
        Assert.Equal(2, output.RootElement.GetProperty("Items").GetArrayLength());
    }

    /// <summary>Resolves relative script files against the configured working directory, including spaces.</summary>
    [Fact]
    public async Task RunsScriptFileWithNamedParameters()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow pwsh {Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "greet user.ps1"), "param($Name) Write-Output \"Hello $Name\"");
            var step = CreateStep();
            step.WorkingDirectory = directory;
            step.ScriptPath = "greet user.ps1";
            step.ParametersJson = """{"Name":"BotNexus"}""";
            await step.RunAsync(new StepExecutionContext());
            Assert.Equal("Hello BotNexus", step.StandardOutput.Trim());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Surfaces non-terminating PowerShell errors and explicit failure exits instead of reporting success.</summary>
    [Theory]
    [InlineData("Write-Error 'script failed'")]
    [InlineData("exit 7")]
    [InlineData("& pwsh -NoLogo -NoProfile -NonInteractive -Command 'exit 9'")]
    public async Task FailsOnScriptErrors(string script)
    {
        var step = CreateStep();
        step.Script = script;
        await Assert.ThrowsAsync<InvalidOperationException>(() => step.RunAsync(new StepExecutionContext()));
    }

    /// <summary>Validates source exclusivity and parameter shape before starting any child process.</summary>
    [Theory]
    [InlineData("", "", "{}")]
    [InlineData("Write-Output 'x'", "file.ps1", "{}")]
    [InlineData("Write-Output 'x'", "", "[]")]
    [InlineData("Write-Output 'x'", "", """{"Name":"one","name":"two"}""")]
    public async Task RejectsInvalidConfiguration(string script, string path, string parameters)
    {
        var step = CreateStep();
        step.Script = script;
        step.ScriptPath = path;
        step.ParametersJson = parameters;
        await Assert.ThrowsAsync<ArgumentException>(() => step.RunAsync(new StepExecutionContext()));
    }

    /// <summary>Reuses the process runner's timeout to terminate a long-running PowerShell script.</summary>
    [Fact]
    public async Task EnforcesProcessTimeout()
    {
        var step = CreateStep();
        step.Script = "Start-Sleep -Seconds 30";
        step.TimeoutSeconds = 1;
        await Assert.ThrowsAsync<TimeoutException>(() => step.RunAsync(new StepExecutionContext()));
    }

    /// <summary>Propagates host cancellation through the same bounded process termination path.</summary>
    [Fact]
    public async Task HonorsHostCancellation()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var step = new RunPowerShell(new RunSettings(true, cancellation.Token)) { Script = "Start-Sleep -Seconds 30" };
        await Assert.ThrowsAsync<TimeoutException>(() => step.RunAsync(new StepExecutionContext()));
    }
}
