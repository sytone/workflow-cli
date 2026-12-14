using System.Diagnostics;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Run process", "Run an external process; requires --allow-process.")]
public sealed class RunProcess(RunSettings settings) : StepBodyAsync
{
    [DiagramInput("Executable file name or path.")]
    public string FileName { get; set; } = "";
    [DiagramInput("Command-line arguments.")]
    public string Arguments { get; set; } = "";
    [DiagramInput("Working directory; empty uses the current directory.")]
    public string WorkingDirectory { get; set; } = "";
    [DiagramInput("Timeout in seconds, from 1 through 3600.")]
    public int TimeoutSeconds { get; set; } = 60;
    [DiagramOutput("Process standard output.")]
    public string StandardOutput { get; private set; } = "";
    [DiagramOutput("Process standard error.")]
    public string StandardError { get; private set; } = "";
    [DiagramOutput("Process exit code.")]
    public int ExitCode { get; private set; }

    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        if (!settings.AllowProcess)
            throw new InvalidOperationException("RunProcess requires --allow-process.");
        if (TimeoutSeconds is < 1 or > 3600)
            throw new ArgumentOutOfRangeException(nameof(TimeoutSeconds));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(FileName, Arguments)
            {
                WorkingDirectory = string.IsNullOrEmpty(WorkingDirectory) ? Environment.CurrentDirectory : WorkingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(settings.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        using var killOnCancel = timeout.Token.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process may exit between the check and the kill.
            }
        });
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            await process.WaitForExitAsync();
            throw new TimeoutException("Process cancelled or timed out.");
        }
        StandardOutput = await stdout;
        StandardError = await stderr;
        ExitCode = process.ExitCode;
        if (ExitCode != 0)
            throw new InvalidOperationException($"Process exited with code {ExitCode}: {StandardError}");
        return ExecutionResult.Next();
    }
}
