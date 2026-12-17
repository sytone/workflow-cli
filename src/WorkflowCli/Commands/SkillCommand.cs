namespace WorkflowCli.Commands;

/// <summary>Distributes the self-contained workflow authoring skill through the installed .NET tool.</summary>
public sealed class SkillCommand : ICliCommand
{
    /// <summary>Gets the root verb for portable skill distribution.</summary>
    public string Name => "skill";
    /// <summary>Gets the explicit destination syntax so distribution never changes agent settings implicitly.</summary>
    public string Usage => "workflow-cli skill <install|export> <directory>";
    /// <summary>Places skill distribution after workflow execution and management commands.</summary>
    public int HelpOrder => 8;

    /// <summary>Installs or exports embedded content without overwriting customizations.</summary>
    public Task<int> ExecuteAsync(string[] args)
    {
        if (args is not [("install" or "export") and var action, var directory]) throw new ArgumentException(Cli.Usage);
        var count = SkillBundle.WriteDirectory(directory);
        Console.WriteLine($"{(action == "install" ? "Installed" : "Exported")} {count} skill files to {Path.GetFullPath(directory)}");
        return Task.FromResult(0);
    }
}
