using System.Diagnostics;
using System.Text;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Runs an explicitly permitted local process so workflows can prototype external tooling.</summary>
/// <param name="settings">Run policy and cancellation shared with the workflow host.</param>
[DiagramStep("Run process", "Run an external process; requires --allow-process.")]
public sealed class RunProcess(RunSettings settings) : StepBodyAsync
{
    /// <summary>Gets or sets the executable to start directly, without an implicit shell.</summary>
    [DiagramInput("Executable file name or path.")]
    public string FileName { get; set; } = "";
    /// <summary>Gets or sets the argument string passed to the executable.</summary>
    [DiagramInput("Command-line arguments.")]
    public string Arguments { get; set; } = "";
    /// <summary>Gets or sets the process directory; an empty value inherits the CLI directory.</summary>
    [DiagramInput("Working directory; empty uses the current directory.")]
    public string WorkingDirectory { get; set; } = "";
    /// <summary>Gets or sets the bounded process deadline in seconds.</summary>
    [DiagramInput("Timeout in seconds, from 1 through 3600.")]
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>Gets captured standard output for workflow output bindings.</summary>
    [DiagramOutput("Process standard output.")]
    public string StandardOutput { get; private set; } = "";
    /// <summary>Gets captured standard error for workflow output bindings.</summary>
    [DiagramOutput("Process standard error.")]
    public string StandardError { get; private set; } = "";
    /// <summary>Gets the process exit code so successful executions can be inspected.</summary>
    [DiagramOutput("Process exit code.")]
    public int ExitCode { get; private set; }

    /// <summary>Gets the encoding required by a specialized runner; null preserves ordinary platform process decoding.</summary>
    internal Encoding? OutputEncoding { get; init; }

    /// <summary>Enforces process opt-in, captures both streams, and stops the process tree on cancellation.</summary>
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
                StandardOutputEncoding = OutputEncoding,
                StandardErrorEncoding = OutputEncoding,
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
