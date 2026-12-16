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
    /// <summary>Reads workflow JSON and supplies CLI defaults only when the definition omits them.</summary>
    public static async Task<JObject> ReadAsync(string path)
    {
        var source = JObject.Parse(await File.ReadAllTextAsync(path));
        ApplyDefaults(source);
        return source;
    }

    /// <summary>Shares data defaults while allowing a long-lived host to choose a recoverable failure policy.</summary>
    internal static void ApplyDefaults(JObject source, string errorBehavior = "Terminate")
    {
        if (source["DataType"] is null)
            source["DataType"] = "WorkflowCli.WorkflowData, WorkflowCli";
        if (source["DefaultErrorBehavior"] is null)
            source["DefaultErrorBehavior"] = errorBehavior;
    }

    /// <summary>Builds a provider with shared process policy, optionally using native SQLite storage instead of memory.</summary>
    public static ServiceProvider CreateProvider(bool allowProcess, CancellationToken cancellationToken, string? sqliteConnection = null)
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
        return services.BuildServiceProvider();
    }

    /// <summary>Loads the JSON DSL through Workflow Core so both commands use the same definition semantics.</summary>
    public static WorkflowDefinition Load(IServiceProvider provider, JObject source) =>
        provider.GetRequiredService<IDefinitionLoader>().LoadDefinition(source.ToString(), Deserializers.Json);
}
