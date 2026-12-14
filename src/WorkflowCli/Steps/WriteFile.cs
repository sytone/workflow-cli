using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class WriteFile : StepBodyAsync
{
    public string Path { get; set; } = "";
    public string Content { get; set; } = "";
    public bool Append { get; set; }
    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        if (Append)
            await File.AppendAllTextAsync(Path, Content);
        else
            await File.WriteAllTextAsync(Path, Content);
        return ExecutionResult.Next();
    }
}
