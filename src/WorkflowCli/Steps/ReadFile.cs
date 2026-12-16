using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli.Steps;

/// <summary>Reads local text into workflow data for file-based prototypes.</summary>
[DiagramStep("Read file", "Read a text file.",
    Guidance = "Use to read local UTF-8 text. Supply an existing accessible file. Relative paths resolve from the CLI/server working directory, not the workflow file's directory. Missing files and access errors fail the step. Content contains the entire file; avoid unbounded inputs.",
    Example = """{"Inputs":{"Path":"\"input.txt\""},"Outputs":{"content":"step.Content"}}""")]
public sealed class ReadFile : StepBodyAsync
{
    /// <summary>Gets or sets the local file path; missing files fail the step.</summary>
    [DiagramInput("Path of the file to read.")]
    public string Path { get; set; } = "";
    /// <summary>Gets the file text for mapping into workflow data.</summary>
    [DiagramOutput("Contents of the file.")]
    public string Content { get; private set; } = "";
    /// <summary>Reads the entire file asynchronously before advancing the workflow.</summary>
    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        Content = await File.ReadAllTextAsync(Path);
        return ExecutionResult.Next();
    }
}
