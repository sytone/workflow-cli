namespace WorkflowCli.Commands;

/// <summary>Loads a workflow without running it so definition and expression errors surface early.</summary>
public sealed class ValidateCommand : ICliCommand
{
    /// <summary>Gets the verb for checking a workflow definition.</summary>
    public string Name => "validate";
    /// <summary>Gets the required definition argument shown in root help.</summary>
    public string Usage => "workflow-cli validate <workflow.json> [--steps <manifest.json>]...";
    /// <summary>Places validation immediately after execution in root help.</summary>
    public int HelpOrder => 1;

    /// <summary>Rejects extra options and loads the definition through the normal workflow configuration.</summary>
    public async Task<int> ExecuteAsync(string[] arguments)
    {
        var (catalog, args) = await WorkflowDefinitionLoader.ReadHostStepsAsync(arguments);
        if (args.Length < 1)
            throw new ArgumentException(Cli.Usage);
        if (args.Length > 1)
            throw new ArgumentException($"Unknown or incomplete option: {args[1]}");
        var (source, plan) = await WorkflowDefinitionLoader.ReadAsync(args[0], catalog);
        using var cancellation = new CancellationTokenSource();
        using var provider = WorkflowDefinitionLoader.CreateProvider(false, cancellation.Token, hostSteps: plan);
        var definition = WorkflowDefinitionLoader.Load(provider, source);
        Console.WriteLine($"Valid: {definition.Id} v{definition.Version}");
        return 0;
    }
}
