using System.Diagnostics;
using System.Text;
using Newtonsoft.Json;

namespace WorkflowCli.Commands;

/// <summary>Bootstraps one Windows tool inside its own inherited job before any tool code can run.</summary>
public sealed class ProcessCommand : ICliCommand
{
    /// <summary>Names the internal launcher once for both dispatch and process-step invocation.</summary>
    internal const string CommandName = "__process";

    /// <summary>Gets the reflection-discovered internal verb.</summary>
    public string Name => CommandName;
    /// <summary>Hides the implementation detail from root help.</summary>
    public string? Usage => null;
    /// <summary>Keeps this hidden command outside ordinary command ordering.</summary>
    public int HelpOrder => int.MaxValue;

    /// <summary>Runs a tool with inherited streams and releases its entire descendant tree when the launcher exits.</summary>
    public async Task<int> ExecuteAsync(string[] args)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The process lifetime launcher requires Windows.");
        if (args.Length != 1) throw new ArgumentException("Expected one encoded process invocation.");
        var invocation = JsonConvert.DeserializeObject<Invocation>(Encoding.UTF8.GetString(Convert.FromBase64String(args[0])))
            ?? throw new ArgumentException("Missing process invocation.");
        WindowsProcessLifetime.EnsureOwned();
        using var process = Process.Start(new ProcessStartInfo(invocation.FileName, invocation.Arguments)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        })
            ?? throw new InvalidOperationException("Could not start the requested process.");
        var output = process.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput());
        var error = process.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError());
        await process.WaitForExitAsync();
        await WindowsProcessLifetime.StopDescendants();
        await Task.WhenAll(output, error);
        return process.ExitCode;
    }

    /// <summary>Transfers arguments as data rather than quoting them through an intermediate command shell.</summary>
    /// <param name="FileName">The executable originally requested by the process step.</param>
    /// <param name="Arguments">The original argument string, interpreted only by the requested executable.</param>
    internal sealed record Invocation(string FileName, string Arguments);
}
