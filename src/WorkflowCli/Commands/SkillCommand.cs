namespace WorkflowCli.Commands;

/// <summary>Distributes the self-contained workflow authoring skill through the installed .NET tool.</summary>
public sealed class SkillCommand : ICliCommand
{
    /// <summary>Gets the root verb for portable skill distribution.</summary>
    public string Name => "skill";
    /// <summary>Gets the explicit destination syntax so exporting never changes agent settings implicitly.</summary>
    public string Usage => "workflow-cli skill export <directory>";
    /// <summary>Places skill distribution after workflow execution and management commands.</summary>
    public int HelpOrder => 8;

    /// <summary>Exports canonical embedded content and reports collisions rather than overwriting customizations.</summary>
    public Task<int> ExecuteAsync(string[] args)
    {
        if (args is not ["export", var directory]) throw new ArgumentException(Cli.Usage);
        var count = SkillBundle.WriteDirectory(directory);
        Console.WriteLine($"Exported {count} skill files to {Path.GetFullPath(directory)}");
        return Task.FromResult(0);
    }
}
