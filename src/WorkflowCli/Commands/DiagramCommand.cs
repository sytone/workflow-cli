using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Services.DefinitionStorage;
using WorkflowCli.Commands;

namespace WorkflowCli;

/// <summary>Provides local draw.io library and conversion operations through the root CLI dispatcher.</summary>
public sealed class DiagramCommand : ICliCommand
{
    /// <summary>Gets the verb used to access diagram operations.</summary>
    public string Name => "diagram";
    /// <summary>Gets the concise root help entry; detailed subcommand help is kept separately.</summary>
    string ICliCommand.Usage => "workflow-cli diagram <new|library|edit|export|import|validate> ...";
    /// <summary>Places diagram operations after the primary workflow commands in root help.</summary>
    public int HelpOrder => 4;
    /// <summary>Forwards root dispatch to the existing diagram entry point for compatibility.</summary>
    public Task<int> ExecuteAsync(string[] args) => RunAsync(args);

    public const string Usage = """
        Usage:
          workflow-cli diagram new <diagram.drawio> <workflow-id> [--force]
          workflow-cli diagram library <library.xml> [--force]
          workflow-cli diagram edit <diagram.drawio> <library.xml> [--editor <executable>] [--force]
          workflow-cli diagram export <workflow.json> <diagram.drawio> [--force]
          workflow-cli diagram import <diagram.drawio> <workflow.json> [--force]
          workflow-cli diagram validate <diagram.drawio>

        Open the generated library in draw.io using File > Open Library from > Device.
        """;

    /// <summary>Parses and executes a diagram subcommand without uploading local files.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var operation = args[0];
        var positional = new List<string>();
        var force = false;
        string? editor = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--force" && !force && operation != "validate")
                force = true;
            else if (args[i] == "--editor" && operation == "edit" && editor is null && i + 1 < args.Length)
                editor = args[++i];
            else if (args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Unknown or incomplete option: {args[i]}");
            else
                positional.Add(args[i]);
        }

        switch (operation)
        {
            case "new" when positional.Count == 2:
                await WriteOutput(positional[0], WorkflowDiagram.New(positional[1]), force);
                break;
            case "library" when positional.Count == 1:
                await WriteOutput(positional[0], DiagramLibrary.Generate(), force);
                break;
            case "export" when positional.Count == 2:
                EnsureDifferent(positional[0], positional[1]);
                await WriteOutput(positional[1], WorkflowDiagram.Export(await ReadInput(positional[0])), force);
                break;
            case "import" when positional.Count == 2:
                EnsureDifferent(positional[0], positional[1]);
                await WriteOutput(positional[1], WorkflowDiagram.Import(await ReadInput(positional[0])), force);
                break;
            case "validate" when positional.Count == 1:
                var workflow = WorkflowDiagram.Import(await ReadInput(positional[0]));
                var source = JObject.Parse(workflow);
                source["DataType"] ??= "WorkflowCli.WorkflowData, WorkflowCli";
                source["DefaultErrorBehavior"] ??= "Terminate";
                var services = new ServiceCollection();
                services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
                services.AddWorkflow();
                services.AddWorkflowDSL();
                using (var provider = services.BuildServiceProvider())
                {
                    var definition = provider.GetRequiredService<IDefinitionLoader>()
                        .LoadDefinition(source.ToString(), Deserializers.Json);
                    Console.WriteLine($"Valid diagram: {definition.Id} v{definition.Version}");
                }
                return 0;
            case "edit" when positional.Count == 2:
                EnsureDifferent(positional[0], positional[1]);
                if (!File.Exists(positional[0]))
                    throw new FileNotFoundException("Diagram not found.", positional[0]);
                var executable = FindEditor(editor);
                await WriteOutput(positional[1], DiagramLibrary.Generate(), force);
                var start = new ProcessStartInfo(executable) { UseShellExecute = false };
                start.ArgumentList.Add(Path.GetFullPath(positional[0]));
                using (Process.Start(start) ?? throw new InvalidOperationException("Could not start draw.io."))
                {
                }
                Console.WriteLine($"Open this library in draw.io: {Path.GetFullPath(positional[1])}");
                return 0;
            default:
                throw new ArgumentException(Usage);
        }

        Console.WriteLine($"Wrote {Path.GetFullPath(operation is "new" or "library" ? positional[0] : positional[1])}");
        return 0;
    }

    /// <summary>Bounds file size before reading to limit diagram conversion memory use.</summary>
    private static async Task<string> ReadInput(string path)
    {
        const long maximumBytes = 32 * 1024 * 1024;
        if (new FileInfo(path).Length > maximumBytes)
            throw new ArgumentException("Input file exceeds the maximum allowed size of 32 MiB.");
        return await File.ReadAllTextAsync(path);
    }

    /// <summary>Creates output without overwriting unless the caller explicitly requests it.</summary>
    private static async Task WriteOutput(string path, string content, bool force)
    {
        await using var stream = new FileStream(path, force ? FileMode.Create : FileMode.CreateNew,
            FileAccess.Write, FileShare.None);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(content);
    }

    /// <summary>Rejects identical input and output paths so conversion cannot overwrite its source.</summary>
    private static void EnsureDifferent(string input, string output)
    {
        if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Input and output paths must be different.");
    }

    /// <summary>Resolves an explicit or locally installed draw.io executable without using a web editor.</summary>
    private static string FindEditor(string? requested)
    {
        if (requested is not null)
        {
            if (!File.Exists(requested))
                throw new FileNotFoundException("The specified draw.io executable was not found.", requested);
            return Path.GetFullPath(requested);
        }

        string[] names = OperatingSystem.IsWindows() ? ["draw.io.exe", "drawio.exe"] : ["draw.io", "drawio"];
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(directory => !string.IsNullOrWhiteSpace(directory)).ToList();
        if (OperatingSystem.IsWindows())
        {
            directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "draw.io"));
            directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "draw.io"));
        }
        else if (OperatingSystem.IsMacOS())
            directories.Add("/Applications/draw.io.app/Contents/MacOS");
        foreach (var directory in directories)
            foreach (var name in names)
            {
                var path = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(path))
                    return path;
            }
        throw new FileNotFoundException("draw.io was not found. Specify its executable with --editor.");
    }
}
