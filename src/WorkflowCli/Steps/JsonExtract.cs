using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Extract JSON value", "Select a value from JSON using a JSONPath expression.")]
public sealed class JsonExtract : StepBody
{
    [DiagramInput("JSON text to parse.")]
    public string Json { get; set; } = "";
    [DiagramInput("JSONPath selecting the value.")]
    public string Path { get; set; } = "";
    [DiagramOutput("Selected value as text or compact JSON.")]
    public string Result { get; private set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        var value = JToken.Parse(Json).SelectToken(Path, errorWhenNoMatch: true)
            ?? throw new InvalidOperationException($"JSON path '{Path}' did not match.");
        Result = value.Type == JTokenType.String ? value.Value<string>()! : value.ToString(Formatting.None);
        return ExecutionResult.Next();
    }
}
