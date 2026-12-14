using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Assert equal", "Fail if the two text values are not equal.")]
public sealed class AssertEqual : StepBody
{
    [DiagramInput("Actual text to compare.")]
    public string Actual { get; set; } = "";
    [DiagramInput("Expected text to compare.")]
    public string Expected { get; set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        if (!string.Equals(Actual, Expected, StringComparison.Ordinal))
            throw new InvalidOperationException("Assertion failed: values are not equal.");
        return ExecutionResult.Next();
    }
}
