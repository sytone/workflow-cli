using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class SetText : StepBody
{
    public string Value { get; set; } = "";
    public string Result { get; private set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Value;
        return ExecutionResult.Next();
    }
}
