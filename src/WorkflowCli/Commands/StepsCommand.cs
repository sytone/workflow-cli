namespace WorkflowCli.Commands;

/// <summary>Lists built-in operations and exports their reflected agent reference pages.</summary>
public sealed class StepsCommand : ICliCommand
{
    /// <summary>Gets the verb for listing built-in steps.</summary>
    public string Name => "steps";
    /// <summary>Gets the catalog listing and optional agent-reference export syntax.</summary>
    public string Usage => "workflow-cli steps [--references <directory>]";
    /// <summary>Places step discovery after workflow validation in root help.</summary>
    public int HelpOrder => 2;

    /// <summary>Lists discovered steps or exports their generated agent guidance without running workflows.</summary>
    public Task<int> ExecuteAsync(string[] args)
    {
        if (args is ["--references", var directory])
        {
            var count = StepReferences.WriteDirectory(directory);
            Console.WriteLine($"Generated {count} step reference files in {Path.GetFullPath(directory)}");
            return Task.FromResult(0);
        }
        if (args.Length != 0)
            throw new ArgumentException(Cli.Usage);
        foreach (var step in StepCatalog.Steps)
            Console.WriteLine($"{step.Type.Name}: {step.Metadata.Description}");
        return Task.FromResult(0);
    }
}
