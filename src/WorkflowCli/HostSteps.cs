using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace WorkflowCli;

/// <summary>Describes one input of a host-defined step so authors and the CLI share a single contract.</summary>
/// <param name="Types">Accepted JSON value types: string, number, integer, boolean, array or object.</param>
/// <param name="Required">Whether a workflow must supply the input.</param>
/// <param name="Description">Author guidance shown by the steps command.</param>
public sealed record HostStepInput(IReadOnlyList<string> Types, bool Required, string Description);

/// <summary>Describes a step that a host application executes after the workflow selects it.</summary>
/// <param name="Type">The namespaced step type authors write in StepType, such as <c>acme/deploy</c>.</param>
/// <param name="Description">What the host does when the step is requested.</param>
/// <param name="Guidance">Optional Markdown guidance about constraints, recovery and side effects.</param>
/// <param name="Inputs">The literal inputs the step accepts, keyed by name.</param>
public sealed record HostStepDefinition(
    string Type, string Description, string Guidance, IReadOnlyDictionary<string, HostStepInput> Inputs);

/// <summary>
/// Loads host step manifests. A host publishes the steps it can execute so workflow JSON can name them directly,
/// while effects stay in the host that owns credentials, idempotency and recovery.
/// </summary>
public sealed class HostStepCatalog
{
    private static readonly Regex Name = new("^[a-z][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ValueTypes = ["string", "number", "integer", "boolean", "array", "object"];
    private readonly Dictionary<string, HostStepDefinition> steps = new(StringComparer.Ordinal);

    /// <summary>Gets an empty catalog for commands run without manifests.</summary>
    public static HostStepCatalog Empty { get; } = new();

    /// <summary>Gets the loaded steps in stable order for listing.</summary>
    public IEnumerable<HostStepDefinition> Steps => steps.Values.OrderBy(step => step.Type, StringComparer.Ordinal);

    /// <summary>Reads manifests and rejects malformed or duplicate step types before any workflow is loaded.</summary>
    public static async Task<HostStepCatalog> LoadAsync(IEnumerable<string> paths)
    {
        var catalog = new HostStepCatalog();
        foreach (var path in paths)
            catalog.Add(JObject.Parse(await File.ReadAllTextAsync(path)), path);
        return catalog;
    }

    /// <summary>Finds a host step by its namespaced type.</summary>
    public bool TryGet(string type, out HostStepDefinition definition) => steps.TryGetValue(type, out definition!);

    /// <summary>Parses one manifest; the namespace prefixes every step so independent hosts cannot collide.</summary>
    private void Add(JObject manifest, string path)
    {
        var ns = Text(manifest, "namespace", path);
        if (!Name.IsMatch(ns))
            throw new ArgumentException($"Host step manifest '{path}' has an invalid namespace '{ns}'.");
        if (manifest["steps"] is not JArray list)
            throw new ArgumentException($"Host step manifest '{path}' must contain a steps array.");
        foreach (var item in list)
        {
            if (item is not JObject step)
                throw new ArgumentException($"Host step manifest '{path}' contains a non-object step.");
            var name = Text(step, "name", path);
            if (!Name.IsMatch(name))
                throw new ArgumentException($"Host step manifest '{path}' has an invalid step name '{name}'.");
            var inputs = new Dictionary<string, HostStepInput>(StringComparer.Ordinal);
            foreach (var input in (step["inputs"] as JObject)?.Properties() ?? [])
            {
                if (input.Value is not JObject spec)
                    throw new ArgumentException($"Input '{input.Name}' of '{ns}/{name}' must be an object.");
                var types = spec["type"] switch
                {
                    JValue { Type: JTokenType.String } single => [(string)single!],
                    JArray many => many.Select(type => (string?)type ?? "").ToArray(),
                    _ => Array.Empty<string>()
                };
                if (types.Length == 0 || types.Any(type => !ValueTypes.Contains(type)))
                    throw new ArgumentException(
                        $"Input '{input.Name}' of '{ns}/{name}' must declare type as one or more of {string.Join(", ", ValueTypes)}.");
                inputs[input.Name] = new HostStepInput(types, (bool?)spec["required"] ?? false, (string?)spec["description"] ?? "");
            }
            var type = $"{ns}/{name}";
            if (!steps.TryAdd(type, new HostStepDefinition(type, Text(step, "description", path), (string?)step["guidance"] ?? "", inputs)))
                throw new ArgumentException($"Host step '{type}' is defined more than once.");
        }
    }

    /// <summary>Reads a required manifest string so missing documentation fails at load time.</summary>
    private static string Text(JObject value, string name, string path) =>
        value[name] is JValue { Type: JTokenType.String } text && !string.IsNullOrWhiteSpace((string?)text)
            ? (string)text!
            : throw new ArgumentException($"Host step manifest '{path}' is missing '{name}'.");
}

/// <summary>Holds the validated literal inputs of each host step in one loaded definition, keyed by step Id.</summary>
public sealed class HostStepPlan
{
    /// <summary>The workflow data key that receives requested host steps in execution order.</summary>
    public const string OutputKey = "hostSteps";

    /// <summary>Gets an empty plan for definitions without host steps.</summary>
    public static HostStepPlan Empty { get; } = new(new Dictionary<string, (string, JObject)>());

    /// <summary>Creates a plan from rewritten steps.</summary>
    private HostStepPlan(IReadOnlyDictionary<string, (string Type, JObject Inputs)> steps) => Steps = steps;

    /// <summary>Gets each host step's type and literal inputs by its workflow step Id.</summary>
    public IReadOnlyDictionary<string, (string Type, JObject Inputs)> Steps { get; }

    /// <summary>
    /// Validates host steps against the catalog and replaces them with the built-in request step. Inputs are literal
    /// JSON values: the CLI never evaluates or executes them, and the host interprets them under its own contract.
    /// </summary>
    public static HostStepPlan Rewrite(JObject source, HostStepCatalog catalog)
    {
        var steps = new Dictionary<string, (string, JObject)>(StringComparer.Ordinal);
        foreach (var step in source.Descendants().OfType<JObject>().ToArray())
        {
            // Objects inside an already rewritten host step's literal inputs are data, not steps.
            if (step.Root != source)
                continue;
            if (step.GetValue("StepType", StringComparison.OrdinalIgnoreCase) is not JValue { Type: JTokenType.String } stepType)
                continue;
            var type = (string)stepType!;
            if (type.Contains(','))
                continue;
            if (!catalog.TryGet(type, out var definition))
                throw new ArgumentException(
                    $"Step type '{type}' is not a .NET type or a host step. Pass the host's manifest with --steps.");
            var id = (string?)step.GetValue("Id", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(id))
                throw new ArgumentException($"Host step '{type}' needs an Id; the host uses it as the operation identity.");
            var inputs = step.GetValue("Inputs", StringComparison.OrdinalIgnoreCase) switch
            {
                null => new JObject(),
                JObject value => value,
                _ => throw new ArgumentException($"Inputs of host step '{id}' must be an object.")
            };
            foreach (var input in inputs.Properties())
            {
                if (!definition.Inputs.TryGetValue(input.Name, out var contract))
                    throw new ArgumentException($"Host step '{id}' ({type}) has no input named '{input.Name}'.");
                if (!contract.Types.Any(expected => Matches(input.Value, expected)))
                    throw new ArgumentException(
                        $"Input '{input.Name}' of host step '{id}' must be {string.Join(" or ", contract.Types)}.");
            }
            var missing = definition.Inputs.Where(input => input.Value.Required && inputs[input.Key] is null).Select(input => input.Key).ToArray();
            if (missing.Length > 0)
                throw new ArgumentException($"Host step '{id}' ({type}) is missing required inputs: {string.Join(", ", missing)}.");
            if (!steps.TryAdd(id, (type, (JObject)inputs.DeepClone())))
                throw new ArgumentException($"Host step Id '{id}' is used more than once.");
            if (step.GetValue("Outputs", StringComparison.OrdinalIgnoreCase) is not null)
                throw new ArgumentException($"Host step '{id}' cannot map Outputs; its effect runs after the workflow completes.");
            foreach (var name in step.Properties().Where(property =>
                         property.Name.Equals("StepType", StringComparison.OrdinalIgnoreCase) ||
                         property.Name.Equals("Inputs", StringComparison.OrdinalIgnoreCase)).Select(property => property.Name).ToArray())
                step.Remove(name);
            step["StepType"] = $"{typeof(HostStep).FullName}, {typeof(HostStep).Assembly.GetName().Name}";
        }
        if (steps.Count > 0 && (string?)source.GetValue("DataType", StringComparison.OrdinalIgnoreCase) != WorkflowData.TypeName)
            throw new ArgumentException("Host steps require the default workflow-cli data dictionary.");
        return steps.Count == 0 ? Empty : new HostStepPlan(steps);
    }

    /// <summary>Checks a literal value against one manifest type name.</summary>
    private static bool Matches(JToken value, string type) => type switch
    {
        "string" => value.Type == JTokenType.String,
        "integer" => value.Type == JTokenType.Integer,
        "number" => value.Type is JTokenType.Integer or JTokenType.Float,
        "boolean" => value.Type == JTokenType.Boolean,
        "array" => value.Type == JTokenType.Array,
        "object" => value.Type == JTokenType.Object,
        _ => false
    };
}

/// <summary>
/// Records a host-defined step instead of performing it. The host reads the ordered requests from the completed
/// workflow data and owns execution, credentials, idempotency and recovery.
/// </summary>
/// <param name="plan">The validated literal inputs for the host steps of the running definition.</param>
public sealed class HostStep(HostStepPlan plan) : StepBody
{
    /// <summary>Appends this step's request, rejecting a second request with the same operation identity.</summary>
    public override ExecutionResult Run(IStepExecutionContext context)
    {
        var id = context.Step.ExternalId;
        if (!plan.Steps.TryGetValue(id, out var step))
            throw new InvalidOperationException($"Host step '{id}' was not loaded from a host step manifest.");
        if (context.Workflow.Data is not WorkflowData data)
            throw new InvalidOperationException("Host steps require the default workflow-cli data dictionary.");
        var requests = data.TryGetValue(HostStepPlan.OutputKey, out var existing) ? existing as JArray : new JArray();
        if (requests is null)
            throw new InvalidOperationException($"Workflow data key '{HostStepPlan.OutputKey}' is reserved for host step requests.");
        if (requests.Any(request => (string?)request["id"] == id))
            throw new InvalidOperationException($"Host step '{id}' was reached more than once; a host step runs at most once per run.");
        requests.Add(new JObject { ["id"] = id, ["type"] = step.Type, ["inputs"] = step.Inputs.DeepClone() });
        data[HostStepPlan.OutputKey] = requests;
        return ExecutionResult.Next();
    }
}
