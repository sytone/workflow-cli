using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Selects values from JSON so workflows can pass structured responses into later steps.</summary>
[DiagramStep("Extract JSON value", "Select a value from JSON using a JSONPath expression.",
    Guidance = "Use to extract a field from HTTP or PowerShell JSON text. Json must contain valid JSON text. Path is a Newtonsoft JSONPath expression. Invalid JSON or a missing match fails the step. Result is the selected string or compact JSON text for other token types, not a live JSON object.",
    Example = """{"Inputs":{"Json":"\"{\\\"status\\\":\\\"ready\\\"}\"","Path":"\"$.status\""},"Outputs":{"status":"step.Result"}}""")]
public sealed class JsonExtract : StepBody
{
    /// <summary>Gets or sets the JSON text to inspect.</summary>
    [DiagramInput("JSON text to parse.")]
    public string Json { get; set; } = "";
    /// <summary>Gets or sets the JSONPath expression identifying the required value.</summary>
    [DiagramInput("JSONPath selecting the value.")]
    public string Path { get; set; } = "";
    /// <summary>Gets the selected string or compact JSON for mapping into workflow data.</summary>
    [DiagramOutput("Selected value as text or compact JSON.")]
    public string Result { get; private set; } = "";
    /// <summary>Extracts the requested token and fails when the path does not match.</summary>
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        var value = JToken.Parse(Json).SelectToken(Path, errorWhenNoMatch: true)
            ?? throw new InvalidOperationException($"JSON path '{Path}' did not match.");
        Result = value.Type == JTokenType.String ? value.Value<string>()! : value.ToString(Formatting.None);
        return ExecutionResult.Next();
    }
}
