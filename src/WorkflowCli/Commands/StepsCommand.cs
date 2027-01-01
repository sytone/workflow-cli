namespace WorkflowCli.Commands;

/// <summary>Lists built-in operations and exports their reflected agent reference pages.</summary>
public sealed class StepsCommand : ICliCommand
{
    /// <summary>Gets the verb for listing built-in steps.</summary>
    public string Name => "steps";
    /// <summary>Gets the catalog listing and optional agent-reference export syntax.</summary>
    public string Usage => "workflow-cli steps [--references <directory>] [--steps <manifest.json>]...";
    /// <summary>Places step discovery after workflow validation in root help.</summary>
    public int HelpOrder => 2;

    /// <summary>Lists discovered and host steps, or exports built-in agent guidance, without running workflows.</summary>
    public async Task<int> ExecuteAsync(string[] arguments)
    {
        var (catalog, args) = await WorkflowDefinitionLoader.ReadHostStepsAsync(arguments);
        if (args is ["--references", var directory])
        {
            var count = StepReferences.WriteDirectory(directory);
            Console.WriteLine($"Generated {count} step reference files in {Path.GetFullPath(directory)}");
            return 0;
        }
        if (args.Length != 0)
            throw new ArgumentException(Cli.Usage);
        foreach (var step in StepCatalog.Steps)
            Console.WriteLine($"{step.Type.Name}: {step.Metadata.Description}");
        foreach (var step in catalog.Steps)
        {
            Console.WriteLine($"{step.Type} (host, {(step.Invoke is null ? "recorded" : "invoked")}): {step.Description}");
            foreach (var (name, input) in step.Inputs.OrderBy(input => input.Key, StringComparer.Ordinal))
                Console.WriteLine($"  {name} ({string.Join("|", input.Types)}{(input.Required ? ", required" : "")}): {input.Description}");
            foreach (var (name, output) in step.Outputs.OrderBy(output => output.Key, StringComparer.Ordinal))
                Console.WriteLine($"  -> <Id>.{name} ({string.Join("|", output.Types)}): {output.Description}");
        }
        return 0;
    }
}
