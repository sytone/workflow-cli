using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Read file", "Read a text file.")]
public sealed class ReadFile : StepBodyAsync
{
    [DiagramInput("Path of the file to read.")]
    public string Path { get; set; } = "";
    [DiagramOutput("Contents of the file.")]
    public string Content { get; private set; } = "";
    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        Content = await File.ReadAllTextAsync(Path);
        return ExecutionResult.Next();
    }
}
