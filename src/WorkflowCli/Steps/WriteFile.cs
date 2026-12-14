using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Writes workflow text to a local file for file-based prototyping.</summary>
[DiagramStep("Write file", "Write or append text to a file.")]
public sealed class WriteFile : StepBodyAsync
{
    /// <summary>Gets or sets the destination path; its parent directory must already exist.</summary>
    [DiagramInput("Path of the file to write.")]
    public string Path { get; set; } = "";
    /// <summary>Gets or sets the text to write.</summary>
    [DiagramInput("Text to write.")]
    public string Content { get; set; } = "";
    /// <summary>Gets or sets whether to retain existing text instead of overwriting it.</summary>
    [DiagramInput("Append instead of overwriting when true.")]
    public bool Append { get; set; }
    /// <summary>Writes or appends the content asynchronously before advancing the workflow.</summary>
    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        if (Append)
            await File.AppendAllTextAsync(Path, Content);
        else
            await File.WriteAllTextAsync(Path, Content);
        return ExecutionResult.Next();
    }
}
