using WorkflowCli;
using WorkflowCli.Commands;

return await Cli.RunAsync(args);

namespace WorkflowCli
{
    /// <summary>Provides the default string-keyed workflow state when a definition does not specify a data type.</summary>
    public sealed class WorkflowData : Dictionary<string, object?>
    {
        /// <summary>The assembly-qualified name that definitions use to select this data type.</summary>
        public const string TypeName = "WorkflowCli.WorkflowData, WorkflowCli";
    }

    /// <summary>Shares run-specific execution policy with steps resolved by dependency injection.</summary>
    /// <param name="AllowProcess">Whether the user explicitly permits the built-in process step.</param>
    /// <param name="CancellationToken">The host cancellation token used to stop long-running steps.</param>
    public sealed record RunSettings(bool AllowProcess, CancellationToken CancellationToken);

    /// <summary>Discovers root commands and translates their errors into consistent CLI exit results.</summary>
    public static class Cli
    {
        private static readonly Lazy<IReadOnlyDictionary<string, ICliCommand>> Commands = new(DiscoverCommands);

        /// <summary>Builds root help from command metadata so new commands do not require a separate registry.</summary>
        internal static string Usage => string.Join(Environment.NewLine,
            new[] { "Usage:" }
                .Concat(Commands.Value.Values.Where(command => command.Usage is not null)
                    .OrderBy(command => command.HelpOrder)
                    .ThenBy(command => command.Name, StringComparer.Ordinal)
                    .Select(command => $"  {command.Usage}"))
                .Concat(["", "Workflows are trusted code. See README.md before running them."]));

        /// <summary>Dispatches a root verb and reports cancellation or failure without hiding the error.</summary>
        public static async Task<int> RunAsync(string[] args)
        {
            try
            {
                if (args.Length == 0 || args[0] is "--help" or "-h")
                    return await Commands.Value["help"].ExecuteAsync([]);
                if (!Commands.Value.TryGetValue(args[0], out var command))
                    throw new ArgumentException(Usage);
                return await command.ExecuteAsync(args[1..]);
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Workflow cancelled or timed out.");
                return 1;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
        }

        /// <summary>Creates commands from this assembly and rejects missing or duplicate names.</summary>
        private static IReadOnlyDictionary<string, ICliCommand> DiscoverCommands()
        {
            var commands = new Dictionary<string, ICliCommand>(StringComparer.Ordinal);
            foreach (var type in typeof(Cli).Assembly.GetTypes()
                .Where(type => type.IsClass && !type.IsAbstract && typeof(ICliCommand).IsAssignableFrom(type)))
            {
                if (Activator.CreateInstance(type) is not ICliCommand command)
                    throw new InvalidOperationException($"Could not create command '{type.FullName}'.");
                if (string.IsNullOrWhiteSpace(command.Name))
                    throw new InvalidOperationException($"Command '{type.FullName}' has no name.");
                if (!commands.TryAdd(command.Name, command))
                    throw new InvalidOperationException($"Duplicate command name '{command.Name}'.");
            }
            return commands;
        }
    }
}
