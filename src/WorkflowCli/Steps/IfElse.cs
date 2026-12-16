using WorkflowCore.Interface;
using WorkflowCore.Models;
using WorkflowCore.Primitives;

namespace WorkflowCli.Steps;

/// <summary>Provides a Boolean-specific facade over native Decide while keeping its saved-outcome routing semantics.</summary>
[DiagramStep("If / else", "Evaluate a Boolean Expression once and route to the true or else target using its outcome.", "decision")]
public sealed class IfElse : StepBody
{
    /// <summary>Gets or sets the Boolean condition whose saved outcome is tested by the outgoing true/else connections.</summary>
    [DiagramInput("Boolean condition evaluated once; outgoing paths test its saved outcome.")]
    public bool Expression { get; set; }

    /// <summary>Delegates outcome creation to Workflow Core rather than implementing a separate branching engine.</summary>
    public override ExecutionResult Run(IStepExecutionContext context) => new Decide { Expression = Expression }.Run(context);
}
