using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class JsonExtract : StepBody
{
    public string Json { get; set; } = "";
    public string Path { get; set; } = "";
    public string Result { get; private set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        var value = JToken.Parse(Json).SelectToken(Path, errorWhenNoMatch: true)
            ?? throw new InvalidOperationException($"JSON path '{Path}' did not match.");
        Result = value.Type == JTokenType.String ? value.Value<string>()! : value.ToString(Formatting.None);
        return ExecutionResult.Next();
    }
}
