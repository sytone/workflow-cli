using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Commands;

/// <summary>Executes a Workflow Core definition with the CLI's cancellation and process policy.</summary>
public sealed class RunCommand : ICliCommand
{
    /// <summary>Gets the case-sensitive verb used to start a workflow.</summary>
    public string Name => "run";
    /// <summary>Gets the supported arguments for generated root help.</summary>
    public string Usage => "workflow-cli run <workflow.json> [--data <data.json>] [--timeout <seconds>] [--allow-process] [--steps <manifest.json>]...";
    /// <summary>Places execution first because it is the CLI's primary operation.</summary>
    public int HelpOrder => 0;

    /// <summary>Validates options, runs the workflow, and reports its data or terminal failure status.</summary>
    public async Task<int> ExecuteAsync(string[] arguments)
    {
        var (catalog, args) = await WorkflowDefinitionLoader.ReadHostStepsAsync(arguments);
        if (args.Length < 1)
            throw new ArgumentException(Cli.Usage);
        string? dataFile = null;
        var timeout = 300;
        var timeoutSpecified = false;
        var allowProcess = false;
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data" when dataFile is null && i + 1 < args.Length:
                    dataFile = args[++i];
                    break;
                case "--timeout" when !timeoutSpecified && i + 1 < args.Length:
                    if (!int.TryParse(args[++i], out timeout) || timeout < 1 || timeout > 86400)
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

        var (source, plan) = await WorkflowDefinitionLoader.ReadAsync(args[0], catalog);
        using var cancellation = new CancellationTokenSource();
        using var provider = WorkflowDefinitionLoader.CreateProvider(allowProcess, cancellation.Token, hostSteps: plan);
        var definition = WorkflowDefinitionLoader.Load(provider, source);
        var data = dataFile is null
            ? Activator.CreateInstance(definition.DataType)
            : JsonConvert.DeserializeObject(await File.ReadAllTextAsync(dataFile), definition.DataType);
        if (data is null)
            throw new ArgumentException("Workflow data must be a non-null JSON object.");
        if (data is WorkflowData supplied && supplied.ContainsKey(HostStepPlan.OutputKey))
            throw new ArgumentException($"Workflow data key '{HostStepPlan.OutputKey}' is reserved for host step requests.");

        cancellation.CancelAfter(TimeSpan.FromSeconds(timeout));
        ConsoleCancelEventHandler cancelHandler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancelHandler;
        var host = provider.GetRequiredService<IWorkflowHost>();
        host.OnStepError += (_, step, error) =>
            Console.Error.WriteLine($"Step '{step.Name ?? step.ExternalId}' failed: {error.Message}");
        try
        {
            host.Start();
            var id = await host.StartWorkflow(definition.Id, definition.Version, data);
            while (true)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var instance = await host.PersistenceStore.GetWorkflowInstance(id);
                if (instance.Status == WorkflowStatus.Complete)
                {
                    Console.WriteLine(JsonConvert.SerializeObject(instance.Data, Formatting.Indented));
                    return 0;
                }
                if (instance.Status is WorkflowStatus.Terminated or WorkflowStatus.Suspended)
                {
                    Console.Error.WriteLine($"Workflow {instance.Status.ToString().ToLowerInvariant()}.");
                    return 1;
                }
                await Task.Delay(100, cancellation.Token);
            }
        }
        finally
        {
            host.Stop();
            Console.CancelKeyPress -= cancelHandler;
        }
    }
}
