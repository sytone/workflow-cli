using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class Replace : StepBody
{
    public string Text { get; set; } = "";
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public string Result { get; private set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Text.Replace(OldValue, NewValue, StringComparison.Ordinal);
        return ExecutionResult.Next();
    }
}
