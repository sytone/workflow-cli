using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class AssertEqual : StepBody
{
    public string Actual { get; set; } = "";
    public string Expected { get; set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        if (!string.Equals(Actual, Expected, StringComparison.Ordinal))
            throw new InvalidOperationException("Assertion failed: values are not equal.");
        return ExecutionResult.Next();
    }
}
