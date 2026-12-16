using System.Diagnostics;

namespace WorkflowCli;

/// <summary>Captures a child CLI invocation so the TUI can display its result without sharing the terminal.</summary>
/// <param name="ExitCode">The child process result used to distinguish success from failure.</param>
/// <param name="Output">Captured standard output, including completed workflow data.</param>
/// <param name="Error">Captured standard error, including step logs and failures.</param>
public sealed record WorkflowCommandResult(int ExitCode, string Output, string Error);

/// <summary>Runs the CLI in a child process to keep workflow output from corrupting the TUI.</summary>
public static class WorkflowCommand
{
    /// <summary>Captures both output streams and terminates the child process tree when cancellation is requested.</summary>
    public static async Task<WorkflowCommandResult> RunAsync(
        IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = CreateStartInfo(arguments);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start workflow CLI.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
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
            await process.WaitForExitAsync();
            await Task.WhenAll(output, error);
            throw;
        }
        return new WorkflowCommandResult(process.ExitCode, await output, await error);
    }

    /// <summary>Builds a self-invocation for either an apphost or dotnet without duplicating executable discovery.</summary>
    internal static ProcessStartInfo CreateStartInfo(IReadOnlyList<string> arguments)
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot determine the CLI executable path.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(executable), "testhost", StringComparison.OrdinalIgnoreCase))
        {
            start.FileName = "dotnet";
            start.ArgumentList.Add(typeof(Cli).Assembly.Location);
        }
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        return start;
    }
}
