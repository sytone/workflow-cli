using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class Concat : StepBody
{
    public string Left { get; set; } = "";
    public string Right { get; set; } = "";
    public string Separator { get; set; } = "";
    public string Result { get; private set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Left + Separator + Right;
        return ExecutionResult.Next();
    }
}
