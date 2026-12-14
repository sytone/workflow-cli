using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class Log : StepBody
{
    public string Message { get; set; } = "";
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        Console.Error.WriteLine(Message);
        return ExecutionResult.Next();
    }
}
