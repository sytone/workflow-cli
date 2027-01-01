using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;
using WorkflowCore.Services.DefinitionStorage;
using WorkflowCli.Steps;

namespace WorkflowCli.Commands;

/// <summary>Shares definition defaults and engine configuration between standalone commands and the durable server.</summary>
internal static class WorkflowDefinitionLoader
{
    /// <summary>Reads workflow JSON, supplies CLI defaults, and replaces host steps with request steps.</summary>
    public static async Task<(JObject Source, HostStepPlan Plan)> ReadAsync(string path, HostStepCatalog catalog)
    {
        var source = JObject.Parse(await File.ReadAllTextAsync(path));
        ApplyDefaults(source);
        return (source, HostStepPlan.Rewrite(source, catalog));
    }

    /// <summary>Separates repeatable <c>--steps</c> manifest options from the remaining command arguments.</summary>
    public static async Task<(HostStepCatalog Catalog, string[] Remaining)> ReadHostStepsAsync(IEnumerable<string> args)
    {
        var manifests = new List<string>();
        var remaining = new List<string>();
        using var arguments = args.GetEnumerator();
        while (arguments.MoveNext())
        {
            if (arguments.Current != "--steps")
                remaining.Add(arguments.Current);
            else if (arguments.MoveNext())
                manifests.Add(arguments.Current);
            else
                throw new ArgumentException("Unknown or incomplete option: --steps");
        }
        return (manifests.Count == 0 ? HostStepCatalog.Empty : await HostStepCatalog.LoadAsync(manifests), remaining.ToArray());
    }

    /// <summary>Shares data defaults while allowing a long-lived host to choose a recoverable failure policy.</summary>
    internal static void ApplyDefaults(JObject source, string errorBehavior = "Terminate")
    {
        if (source["DataType"] is null)
            source["DataType"] = WorkflowData.TypeName;
        if (source["DefaultErrorBehavior"] is null)
            source["DefaultErrorBehavior"] = errorBehavior;
    }

    /// <summary>Builds a provider with shared process policy, optionally using native SQLite storage instead of memory.</summary>
    public static ServiceProvider CreateProvider(bool allowProcess, CancellationToken cancellationToken,
        string? sqliteConnection = null, HostStepPlan? hostSteps = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace)
            .SetMinimumLevel(LogLevel.Warning));
        services.AddWorkflow(options =>
        {
            options.UsePollInterval(TimeSpan.FromMilliseconds(100));
            options.UseIdleTime(TimeSpan.FromMilliseconds(50));
            if (sqliteConnection is not null)
                options.UseSqlite(sqliteConnection, canCreateDB: true);
        });
        services.AddWorkflowDSL();
        services.AddSingleton(new RunSettings(allowProcess, cancellationToken));
        foreach (var step in StepCatalog.Steps)
            services.AddTransient(step.Type);
        services.AddSingleton(hostSteps ?? HostStepPlan.Empty);
        services.AddTransient<HostStep>();
        return services.BuildServiceProvider();
    }

    /// <summary>Loads the JSON DSL through Workflow Core so both commands use the same definition semantics.</summary>
    public static WorkflowDefinition Load(IServiceProvider provider, JObject source) =>
        provider.GetRequiredService<IDefinitionLoader>().LoadDefinition(source.ToString(), Deserializers.Json);
}
