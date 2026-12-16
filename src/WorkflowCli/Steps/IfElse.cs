using WorkflowCore.Interface;
using WorkflowCore.Models;
using WorkflowCore.Primitives;

namespace WorkflowCli.Steps;

/// <summary>Provides a Boolean-specific facade over native Decide while keeping its saved-outcome routing semantics.</summary>
[DiagramStep("If / else", "Evaluate a Boolean Expression once and route to the true or else target using its outcome.", "decision",
    Guidance = """
        Use for one Boolean choice with paired true/else targets. Expression defaults to false. This wrapper delegates to native Decide; it is not a Do container.
        Add `SelectNextStep` with `{"TruePath":"Convert.ToBoolean(outcome)","ElsePath":"!Convert.ToBoolean(outcome)"}`. Define both distinct target steps in the same scope. Do not add an unconditional NextStepId to the paired pattern. Explicitly connect the selected paths to a common continuation when needed. The example only evaluates the condition; add both routes to make a complete branch.
        """,
    Example = """{"Inputs":{"Expression":"true"}}""")]
public sealed class IfElse : StepBody
{
    /// <summary>Gets or sets the Boolean condition whose saved outcome is tested by the outgoing true/else connections.</summary>
    [DiagramInput("Boolean condition evaluated once; outgoing paths test its saved outcome.")]
    public bool Expression { get; set; }

    /// <summary>Delegates outcome creation to Workflow Core rather than implementing a separate branching engine.</summary>
    public override ExecutionResult Run(IStepExecutionContext context) => new Decide { Expression = Expression }.Run(context);
}
