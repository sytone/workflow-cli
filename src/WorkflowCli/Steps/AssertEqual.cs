using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Checks workflow data against an expected value so prototypes can fail on incorrect results.</summary>
[DiagramStep("Assert equal", "Fail if the two text values are not equal.",
    Guidance = "Use as a prototype or SDLC quality gate. Both inputs default to empty text; bind both to avoid a meaningless empty/empty success. Comparison is ordinal and case-sensitive. A mismatch fails the step and follows the workflow's configured error policy.",
    Example = """{"Inputs":{"Actual":"\"ready\"","Expected":"\"ready\""}}""")]
public sealed class AssertEqual : StepBody
{
    /// <summary>Gets or sets the observed text supplied by a workflow expression.</summary>
    [DiagramInput("Actual text to compare.")]
    public string Actual { get; set; } = "";
    /// <summary>Gets or sets the expected text used for the ordinal comparison.</summary>
    [DiagramInput("Expected text to compare.")]
    public string Expected { get; set; } = "";
    /// <summary>Fails on an ordinal mismatch so a workflow cannot silently pass an assertion.</summary>
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        if (!string.Equals(Actual, Expected, StringComparison.Ordinal))
            throw new InvalidOperationException("Assertion failed: values are not equal.");
        return ExecutionResult.Next();
    }
}
