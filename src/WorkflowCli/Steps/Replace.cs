using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Transforms workflow text using deterministic ordinal replacement.</summary>
[DiagramStep("Replace text", "Replace all ordinal matches in a text value.",
    Guidance = "Use for deterministic literal text substitution, not regular expressions. OldValue must be nonempty or the step fails. Matching is ordinal and case-sensitive. NewValue may be empty to remove matches. Map Result to retain the transformed text.",
    Example = """{"Inputs":{"Text":"\"build pending\"","OldValue":"\"pending\"","NewValue":"\"ready\""},"Outputs":{"status":"step.Result"}}""")]
public sealed class Replace : StepBody
{
    /// <summary>Gets or sets the text to transform.</summary>
    [DiagramInput("Text to modify.")]
    public string Text { get; set; } = "";
    /// <summary>Gets or sets the nonempty text to find using ordinal comparison.</summary>
    [DiagramInput("Text to find.")]
    public string OldValue { get; set; } = "";
    /// <summary>Gets or sets the text substituted for each match.</summary>
    [DiagramInput("Replacement text.")]
    public string NewValue { get; set; } = "";
    /// <summary>Gets the transformed text for mapping into workflow data.</summary>
    [DiagramOutput("Text after replacement.")]
    public string Result { get; private set; } = "";
    /// <summary>Replaces all ordinal matches and advances the workflow.</summary>
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Text.Replace(OldValue, NewValue, StringComparison.Ordinal);
        return ExecutionResult.Next();
    }
}
