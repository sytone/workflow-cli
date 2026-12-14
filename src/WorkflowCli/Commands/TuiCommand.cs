namespace WorkflowCli.Commands;

/// <summary>Starts the terminal interface with the same execution safeguards as the CLI.</summary>
public sealed class TuiCommand : ICliCommand
{
    /// <summary>Gets the verb for starting the interactive interface.</summary>
    public string Name => "tui";
    /// <summary>Gets the TUI options displayed in root help.</summary>
    public string Usage => "workflow-cli tui [--timeout <seconds>] [--allow-process]";
    /// <summary>Places the interactive interface after the basic CLI commands.</summary>
    public int HelpOrder => 3;

    /// <summary>Checks the run policy and terminal availability before initializing the interface.</summary>
    public Task<int> ExecuteAsync(string[] args)
    {
        var timeout = 300;
        var timeoutSpecified = false;
        var allowProcess = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--timeout" when !timeoutSpecified && i + 1 < args.Length:
                    if (!int.TryParse(args[++i], out timeout) || timeout is < 1 or > 86400)
                        throw new ArgumentException("--timeout must be between 1 and 86400 seconds.");
                    timeoutSpecified = true;
                    break;
                case "--allow-process" when !allowProcess:
                    allowProcess = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown or incomplete option: {args[i]}");
            }
        }
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new InvalidOperationException("The TUI requires an interactive terminal.");
        return Task.FromResult(WorkflowTui.Run(timeout, allowProcess));
    }
}
