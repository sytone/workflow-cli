using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Set text", "Copy a text value to the result.")]
public sealed class SetText : StepBody
{
    [DiagramInput("Text to copy.")]
    public string Value { get; set; } = "";
    [DiagramOutput("Copied text.")]
    public string Result { get; private set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Value;
        return ExecutionResult.Next();
    }
}
