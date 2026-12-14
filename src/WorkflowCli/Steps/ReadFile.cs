using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

public sealed class ReadFile : StepBodyAsync
{
    public string Path { get; set; } = "";
    public string Content { get; private set; } = "";
    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        Content = await File.ReadAllTextAsync(Path);
        return ExecutionResult.Next();
    }
}
