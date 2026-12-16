using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Copies text into an output so a workflow expression can assign it to shared data.</summary>
[DiagramStep("Set text", "Copy a text value to the result.",
    Guidance = "Use to assign text into shared workflow state. Value defaults to empty text. Bind Result through Outputs; setting Value alone does not write a data field. This step does not create a separate output object.",
    Example = """{"Inputs":{"Value":"\"ready\""},"Outputs":{"status":"step.Result"}}""")]
public sealed class SetText : StepBody
{
    /// <summary>Gets or sets the text supplied by a workflow expression.</summary>
    [DiagramInput("Text to copy.")]
    public string Value { get; set; } = "";
    /// <summary>Gets the copied text for mapping into workflow data.</summary>
    [DiagramOutput("Copied text.")]
    public string Result { get; private set; } = "";
    /// <summary>Copies the input to the output and advances the workflow.</summary>
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Result = Value;
        return ExecutionResult.Next();
    }
}
