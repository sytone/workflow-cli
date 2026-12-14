using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Concatenate text", "Join two text values with a separator.")]
public sealed class Concat : StepBody
{
    [DiagramInput("Text before the separator.")]
    public string Left { get; set; } = "";
    [DiagramInput("Text after the separator.")]
    public string Right { get; set; } = "";
    [DiagramInput("Text inserted between the values.")]
    public string Separator { get; set; } = "";
    [DiagramOutput("Combined text.")]
    public string Result { get; private set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Left + Separator + Right;
        return ExecutionResult.Next();
    }
}
