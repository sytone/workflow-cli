using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Replace text", "Replace all ordinal matches in a text value.")]
public sealed class Replace : StepBody
{
    [DiagramInput("Text to modify.")]
    public string Text { get; set; } = "";
    [DiagramInput("Text to find.")]
    public string OldValue { get; set; } = "";
    [DiagramInput("Replacement text.")]
    public string NewValue { get; set; } = "";
    [DiagramOutput("Text after replacement.")]
    public string Result { get; private set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Text.Replace(OldValue, NewValue, StringComparison.Ordinal);
        return ExecutionResult.Next();
    }
}
