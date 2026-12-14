using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;
using WorkflowCore.Services.DefinitionStorage;
using WorkflowCli.Steps;

namespace WorkflowCli.Commands;

/// <summary>Shares definition defaults and engine configuration between run and validation commands.</summary>
internal static class WorkflowDefinitionLoader
{
    /// <summary>Reads workflow JSON and supplies CLI defaults only when the definition omits them.</summary>
    public static async Task<JObject> ReadAsync(string path)
    {
        var source = JObject.Parse(await File.ReadAllTextAsync(path));
        if (source["DataType"] is null)
            source["DataType"] = "WorkflowCli.WorkflowData, WorkflowCli";
        if (source["DefaultErrorBehavior"] is null)
            source["DefaultErrorBehavior"] = "Terminate";
        return source;
    }

    /// <summary>Builds a disposable Workflow Core provider with the run's process policy and cancellation token.</summary>
    public static ServiceProvider CreateProvider(bool allowProcess, CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace)
            .SetMinimumLevel(LogLevel.Warning));
        services.AddWorkflow(options =>
        {
            options.UsePollInterval(TimeSpan.FromMilliseconds(100));
            options.UseIdleTime(TimeSpan.FromMilliseconds(50));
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
