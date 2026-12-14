namespace WorkflowCli.Commands;

/// <summary>Lists built-in steps so users can discover the available workflow operations.</summary>
public sealed class StepsCommand : ICliCommand
{
    /// <summary>Gets the verb for listing built-in steps.</summary>
    public string Name => "steps";
    /// <summary>Gets the argument-free form shown in root help.</summary>
    public string Usage => "workflow-cli steps";
    /// <summary>Places step discovery after workflow validation in root help.</summary>
    public int HelpOrder => 2;

    /// <summary>Rejects extra arguments and prints the supported built-in step names.</summary>
    public Task<int> ExecuteAsync(string[] args)
    {
        if (args.Length != 0)
            throw new ArgumentException(Cli.Usage);
        Console.WriteLine("Log, SetText, Concat, Replace, JsonExtract, AssertEqual, ReadFile, WriteFile, HttpRequest, RunProcess");
        return Task.FromResult(0);
    }
}
