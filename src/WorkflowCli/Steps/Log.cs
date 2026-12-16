using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Writes workflow diagnostics without mixing them into the JSON result on standard output.</summary>
[DiagramStep("Log message", "Write a message to standard error.",
    Guidance = "Use for workflow diagnostics without corrupting the final stdout JSON. Message defaults to empty text. There are no output properties. Do not log secrets or sensitive input data. Retries may repeat a diagnostic.",
    Example = """{"Inputs":{"Message":"\"Starting workflow\""}}""")]
public sealed class Log : StepBody
{
    /// <summary>Gets or sets the workflow-supplied diagnostic text.</summary>
    [DiagramInput("Message to write.")]
    public string Message { get; set; } = "";
    /// <summary>Writes the message to standard error and advances the workflow.</summary>
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Console.Error.WriteLine(Message);
        return ExecutionResult.Next();
    }
}
