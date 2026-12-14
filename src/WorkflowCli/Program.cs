using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;
using WorkflowCore.Services.DefinitionStorage;
using WorkflowCli;
using WorkflowCli.Steps;

return await Cli.RunAsync(args);

namespace WorkflowCli
{
    public sealed class WorkflowData : Dictionary<string, object?>
    {
    }

    public sealed record RunSettings(bool AllowProcess, CancellationToken CancellationToken);

    public static class Cli
    {
        private const string Usage = """
            Usage:
              workflow-cli run <workflow.json> [--data <data.json>] [--timeout <seconds>] [--allow-process]
              workflow-cli validate <workflow.json>
              workflow-cli steps
              workflow-cli tui [--timeout <seconds>] [--allow-process]
              workflow-cli diagram <new|library|edit|export|import|validate> ...

            Workflows are trusted code. See README.md before running them.
            """;

        public static async Task<int> RunAsync(string[] args)
        {
            if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
            {
                Console.WriteLine(Usage);
                return 0;
            }
            if (args is ["steps"])
            {
                Console.WriteLine("Log, SetText, Concat, Replace, JsonExtract, AssertEqual, ReadFile, WriteFile, HttpRequest, RunProcess");
                return 0;
            }

            try
            {
                if (args[0] == "diagram")
                    return await DiagramCommand.RunAsync(args[1..]);
                if (args[0] == "tui")
                {
                    var tuiTimeout = 300;
                    var tuiTimeoutSpecified = false;
                    var tuiAllowProcess = false;
                    for (var i = 1; i < args.Length; i++)
                    {
                        switch (args[i])
                        {
                            case "--timeout" when !tuiTimeoutSpecified && i + 1 < args.Length:
                                if (!int.TryParse(args[++i], out tuiTimeout) || tuiTimeout is < 1 or > 86400)
                                    throw new ArgumentException("--timeout must be between 1 and 86400 seconds.");
                                tuiTimeoutSpecified = true;
                                break;
                            case "--allow-process" when !tuiAllowProcess:
                                tuiAllowProcess = true;
                                break;
                            default:
                                throw new ArgumentException($"Unknown or incomplete option: {args[i]}");
                        }
                    }
                    if (Console.IsInputRedirected || Console.IsOutputRedirected)
                        throw new InvalidOperationException("The TUI requires an interactive terminal.");
                    return WorkflowTui.Run(tuiTimeout, tuiAllowProcess);
                }
                if (args.Length < 2 || args[0] is not ("run" or "validate"))
                    throw new ArgumentException(Usage);

                string? dataFile = null;
                var timeout = 300;
                var timeoutSpecified = false;
                var allowProcess = false;
                for (var i = 2; i < args.Length; i++)
                {
                    switch (args[i])
                    {
                        case "--data" when args[0] == "run" && dataFile is null && i + 1 < args.Length:
                            dataFile = args[++i];
                            break;
                        case "--timeout" when args[0] == "run" && !timeoutSpecified && i + 1 < args.Length:
                            if (!int.TryParse(args[++i], out timeout) || timeout < 1 || timeout > 86400)
                                throw new ArgumentException("--timeout must be between 1 and 86400 seconds.");
                            timeoutSpecified = true;
                            break;
                        case "--allow-process" when args[0] == "run" && !allowProcess:
                            allowProcess = true;
                            break;
                        default:
                            throw new ArgumentException($"Unknown or incomplete option: {args[i]}");
                    }
                }

                var source = JObject.Parse(await File.ReadAllTextAsync(args[1]));
                if (source["DataType"] is null)
                    source["DataType"] = "WorkflowCli.WorkflowData, WorkflowCli";
                if (source["DefaultErrorBehavior"] is null)
                    source["DefaultErrorBehavior"] = "Terminate";

                using var cancellation = new CancellationTokenSource();
                var services = new ServiceCollection();
                services.AddLogging(builder => builder.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace)
                    .SetMinimumLevel(LogLevel.Warning));
                services.AddWorkflow(options =>
                {
                    options.UsePollInterval(TimeSpan.FromMilliseconds(100));
                    options.UseIdleTime(TimeSpan.FromMilliseconds(50));
                });
                services.AddWorkflowDSL();
                services.AddSingleton(new RunSettings(allowProcess, cancellation.Token));
                services.AddTransient<RunProcess>();
                services.AddTransient<HttpRequest>();
                using var provider = services.BuildServiceProvider();
                var definition = provider.GetRequiredService<IDefinitionLoader>()
                    .LoadDefinition(source.ToString(), Deserializers.Json);

                if (args[0] == "validate")
                {
                    Console.WriteLine($"Valid: {definition.Id} v{definition.Version}");
                    return 0;
                }

                var data = dataFile is null
                    ? Activator.CreateInstance(definition.DataType)
                    : JsonConvert.DeserializeObject(await File.ReadAllTextAsync(dataFile), definition.DataType);
                if (data is null)
                    throw new ArgumentException("Workflow data must be a non-null JSON object.");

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
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Workflow cancelled or timed out.");
                return 1;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
        }
    }
}
