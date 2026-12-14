using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

[DiagramStep("Write file", "Write or append text to a file.")]
public sealed class WriteFile : StepBodyAsync
{
    [DiagramInput("Path of the file to write.")]
    public string Path { get; set; } = "";
    [DiagramInput("Text to write.")]
    public string Content { get; set; } = "";
    [DiagramInput("Append instead of overwriting when true.")]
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
