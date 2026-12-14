using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Log message", "Write a message to standard error.")]
public sealed class Log : StepBody
{
    [DiagramInput("Message to write.")]
    public string Message { get; set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Console.Error.WriteLine(Message);
        return ExecutionResult.Next();
    }
}
