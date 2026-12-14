namespace WorkflowCli.Commands;

/// <summary>Displays generated root help so newly discovered commands are included automatically.</summary>
public sealed class HelpCommand : ICliCommand
{
    /// <summary>Gets the verb used to request help explicitly.</summary>
    public string Name => "help";
    /// <summary>Omits a separate help entry to preserve the existing root usage display.</summary>
    public string? Usage => null;
    /// <summary>Places this hidden command after the visible entries if it is ever shown.</summary>
    public int HelpOrder => 5;

    /// <summary>Prints root usage and ignores extra arguments to retain the existing help behavior.</summary>
    public Task<int> ExecuteAsync(string[] args)
    {
        Console.WriteLine(Cli.Usage);
        return Task.FromResult(0);
    }
}
