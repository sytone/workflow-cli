using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Combines two workflow values so later steps can consume a single string.</summary>
[DiagramStep("Concatenate text", "Join two text values with a separator.",
    Guidance = "Use to assemble text without a script. Left, Right, and Separator default to empty strings. Map Result to a shared data key for downstream steps. This step has no external side effects.",
    Example = """{"Inputs":{"Left":"\"Hello\"","Right":"\"BotNexus\"","Separator":"\", \""},"Outputs":{"greeting":"step.Result"}}""")]
public sealed class Concat : StepBody
{
    /// <summary>Gets or sets the text preceding the separator.</summary>
    [DiagramInput("Text before the separator.")]
    public string Left { get; set; } = "";
    /// <summary>Gets or sets the text following the separator.</summary>
    [DiagramInput("Text after the separator.")]
    public string Right { get; set; } = "";
    /// <summary>Gets or sets the text inserted between the two inputs.</summary>
    [DiagramInput("Text inserted between the values.")]
    public string Separator { get; set; } = "";
    /// <summary>Gets the combined text for mapping into workflow data.</summary>
    [DiagramOutput("Combined text.")]
    public string Result { get; private set; } = "";
    /// <summary>Produces the combined result and advances the workflow.</summary>
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Left + Separator + Right;
        return ExecutionResult.Next();
    }
}
