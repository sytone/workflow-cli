using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Copies text into an output so a workflow expression can assign it to shared data.</summary>
[DiagramStep("Set text", "Copy a text value to the result.")]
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
