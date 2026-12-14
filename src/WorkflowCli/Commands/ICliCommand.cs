namespace WorkflowCli.Commands;

/// <summary>Defines discoverable root commands so new CLI verbs need no central registration.</summary>
public interface ICliCommand
{
    /// <summary>Gets the unique, case-sensitive verb used to dispatch the command.</summary>
    string Name { get; }
    /// <summary>Gets the root help entry, or null when the command should be hidden from the list.</summary>
    string? Usage { get; }
    /// <summary>Gets the display priority so help remains stable independently of reflection order.</summary>
    int HelpOrder { get; }
    /// <summary>Executes arguments after the root verb and returns the CLI exit code.</summary>
    Task<int> ExecuteAsync(string[] args);
}
