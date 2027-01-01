using System.Net.Http;
using System.Text;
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

/// <summary>Describes one value a host returns from an invoked step.</summary>
/// <param name="Types">JSON value types the host may return; null is always accepted.</param>
/// <param name="Description">Author guidance shown by the steps command.</param>
public sealed record HostStepOutput(IReadOnlyList<string> Types, string Description);

/// <summary>
/// How the CLI calls the host when a workflow reaches the step. <c>{env:NAME}</c> in the URL or a header value is
/// read from the CLI's environment at call time, so per-run endpoints and tokens never appear in files.
/// </summary>
/// <param name="Url">The HTTP or HTTPS endpoint that receives a POST for each reached step.</param>
/// <param name="Headers">String-valued request headers.</param>
/// <param name="TimeoutSeconds">The per-call deadline, from 1 through 3600 seconds.</param>
public sealed record HostStepInvoke(string Url, IReadOnlyDictionary<string, string> Headers, int TimeoutSeconds);

/// <summary>Describes a step that a host application performs for the workflow.</summary>
/// <param name="Type">The namespaced step type authors write in StepType, such as <c>acme/deploy</c>.</param>
/// <param name="Description">What the host does when the step is reached.</param>
/// <param name="Guidance">Optional Markdown guidance about constraints, recovery and side effects.</param>
/// <param name="Inputs">The literal inputs the step accepts, keyed by name.</param>
/// <param name="Outputs">Values the host returns, written to workflow data as <c>&lt;step Id&gt;.&lt;name&gt;</c>.</param>
/// <param name="Invoke">How the CLI calls the host; when absent the step is recorded for the host to run afterwards.</param>
public sealed record HostStepDefinition(
    string Type, string Description, string Guidance, IReadOnlyDictionary<string, HostStepInput> Inputs,
    IReadOnlyDictionary<string, HostStepOutput> Outputs, HostStepInvoke? Invoke);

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
        var sharedInvoke = ReadInvoke(manifest["invoke"], $"manifest '{path}'");
        foreach (var item in list)
        {
            if (item is not JObject step)
                throw new ArgumentException($"Host step manifest '{path}' contains a non-object step.");
            var name = Text(step, "name", path);
            if (!Name.IsMatch(name))
                throw new ArgumentException($"Host step manifest '{path}' has an invalid step name '{name}'.");
            var type = $"{ns}/{name}";
            var inputs = new Dictionary<string, HostStepInput>(StringComparer.Ordinal);
            foreach (var input in (step["inputs"] as JObject)?.Properties() ?? [])
            {
                var spec = Spec(input, $"Input '{input.Name}' of '{type}'");
                inputs[input.Name] = new HostStepInput(Types(spec, $"Input '{input.Name}' of '{type}'"),
                    (bool?)spec["required"] ?? false, (string?)spec["description"] ?? "");
            }
            var outputs = new Dictionary<string, HostStepOutput>(StringComparer.Ordinal);
            foreach (var output in (step["outputs"] as JObject)?.Properties() ?? [])
            {
                if (!Name.IsMatch(output.Name))
                    throw new ArgumentException($"Output '{output.Name}' of '{type}' must be lowercase letters, digits and '-'.");
                var spec = Spec(output, $"Output '{output.Name}' of '{type}'");
                outputs[output.Name] = new HostStepOutput(Types(spec, $"Output '{output.Name}' of '{type}'"), (string?)spec["description"] ?? "");
            }
            var invoke = ReadInvoke(step["invoke"], $"'{type}'") ?? sharedInvoke;
            if (outputs.Count > 0 && invoke is null)
                throw new ArgumentException($"Host step '{type}' declares outputs, so it needs an invoke block.");
            if (!steps.TryAdd(type, new HostStepDefinition(type, Text(step, "description", path), (string?)step["guidance"] ?? "", inputs, outputs, invoke)))
                throw new ArgumentException($"Host step '{type}' is defined more than once.");
        }
    }

    /// <summary>Reads an input or output specification object.</summary>
    private static JObject Spec(JProperty property, string label) =>
        property.Value as JObject ?? throw new ArgumentException($"{label} must be an object.");

    /// <summary>Reads the declared JSON value types of an input or output.</summary>
    private static string[] Types(JObject spec, string label)
    {
        var types = spec["type"] switch
        {
            JValue { Type: JTokenType.String } single => [(string)single!],
            JArray many => many.Select(type => (string?)type ?? "").ToArray(),
            _ => Array.Empty<string>()
        };
        if (types.Length == 0 || types.Any(type => !ValueTypes.Contains(type)))
            throw new ArgumentException($"{label} must declare type as one or more of {string.Join(", ", ValueTypes)}.");
        return types;
    }

    /// <summary>Reads an optional invoke block; only HTTP is supported, and it is checked before any workflow runs.</summary>
    private static HostStepInvoke? ReadInvoke(JToken? token, string label)
    {
        if (token is null)
            return null;
        if (token is not JObject { Count: 1 } invoke || invoke["http"] is not JObject http)
            throw new ArgumentException($"The invoke block of {label} must contain exactly one 'http' object.");
        if (http["url"] is not JValue { Type: JTokenType.String } url || string.IsNullOrWhiteSpace((string?)url))
            throw new ArgumentException($"The http invoke block of {label} needs a url.");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in (http["headers"] as JObject)?.Properties() ?? [])
            headers[header.Name] = header.Value.Type == JTokenType.String
                ? (string)header.Value!
                : throw new ArgumentException($"Header '{header.Name}' in the invoke block of {label} must be a string.");
        var timeout = (int?)http["timeoutSeconds"] ?? 60;
        if (timeout is < 1 or > 3600)
            throw new ArgumentException($"timeoutSeconds in the invoke block of {label} must be from 1 through 3600.");
        return new HostStepInvoke((string)url!, headers, timeout);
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
    public static HostStepPlan Empty { get; } = new(new Dictionary<string, (HostStepDefinition, JObject)>());

    /// <summary>Creates a plan from rewritten steps.</summary>
    private HostStepPlan(IReadOnlyDictionary<string, (HostStepDefinition Definition, JObject Inputs)> steps) => Steps = steps;

    /// <summary>Gets each host step's definition and literal inputs by its workflow step Id.</summary>
    public IReadOnlyDictionary<string, (HostStepDefinition Definition, JObject Inputs)> Steps { get; }

    /// <summary>
    /// Validates host steps against the catalog and replaces them with the built-in request step. Inputs are literal
    /// JSON values: the CLI never evaluates or executes them, and the host interprets them under its own contract.
    /// </summary>
    public static HostStepPlan Rewrite(JObject source, HostStepCatalog catalog)
    {
        var steps = new Dictionary<string, (HostStepDefinition, JObject)>(StringComparer.Ordinal);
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
            if (!steps.TryAdd(id, (definition, (JObject)inputs.DeepClone())))
                throw new ArgumentException($"Host step Id '{id}' is used more than once.");
            if (step.GetValue("Outputs", StringComparison.OrdinalIgnoreCase) is not null)
                throw new ArgumentException(definition.Invoke is null
                    ? $"Host step '{id}' cannot map Outputs; its effect runs after the workflow completes."
                    : $"Host step '{id}' cannot map Outputs; its outputs are written to data as '{id}.<output>'.");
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
    internal static bool Matches(JToken value, string type) => type switch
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
/// Runs a host-defined step. A step with an invoke block calls the host and writes its declared outputs to the workflow
/// data, so later steps can branch on the result. A step without one is recorded in <c>hostSteps</c> for the host to
/// run after the workflow completes. Either way the host owns credentials, idempotency and recovery.
/// </summary>
/// <param name="plan">The validated literal inputs for the host steps of the running definition.</param>
/// <param name="settings">Run cancellation, so a host call stops when the workflow is cancelled or times out.</param>
public sealed class HostStep(HostStepPlan plan, RunSettings settings) : StepBodyAsync
{
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly Regex Environment = new(@"\{env:([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant);
    private const int MaxResponseCharacters = 1024 * 1024;

    /// <summary>Calls or records this step, rejecting a second visit to the same operation identity.</summary>
    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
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
        var request = new JObject { ["id"] = id, ["type"] = step.Definition.Type, ["inputs"] = step.Inputs.DeepClone() };
        if (step.Definition.Invoke is { } invoke)
        {
            var outputs = await Call(invoke, step.Definition, request);
            foreach (var (name, _) in step.Definition.Outputs)
                data[$"{id}.{name}"] = outputs[name]?.DeepClone() ?? JValue.CreateNull();
            request["invoked"] = true;
        }
        requests.Add(request);
        data[HostStepPlan.OutputKey] = requests;
        return ExecutionResult.Next();
    }

    /// <summary>POSTs the request to the host and returns its declared outputs; any transport or contract failure fails the step.</summary>
    private async Task<JObject> Call(HostStepInvoke invoke, HostStepDefinition definition, JObject request)
    {
        var url = Expand(invoke.Url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"Host step '{definition.Type}' must be invoked at an absolute http or https URL.");
        using var message = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(request.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json")
        };
        foreach (var (name, value) in invoke.Headers)
            message.Headers.Add(name, Expand(value));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(settings.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(invoke.TimeoutSeconds));
        using var response = await Client.SendAsync(message, timeout.Token);
        var body = await response.Content.ReadAsStringAsync(timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Host step '{(string?)request["id"]}' failed with HTTP {(int)response.StatusCode}: {(body.Length > 500 ? body[..500] : body)}");
        if (body.Length > MaxResponseCharacters)
            throw new InvalidOperationException($"Host step '{(string?)request["id"]}' returned more than {MaxResponseCharacters} characters.");
        var outputs = (body.Length == 0 ? new JObject() : JObject.Parse(body))["outputs"] switch
        {
            null => new JObject(),
            JObject value => value,
            _ => throw new InvalidOperationException($"Host step '{(string?)request["id"]}' returned outputs that are not an object.")
        };
        foreach (var output in outputs.Properties())
        {
            if (!definition.Outputs.TryGetValue(output.Name, out var contract))
                throw new InvalidOperationException($"Host step '{(string?)request["id"]}' returned undeclared output '{output.Name}'.");
            if (output.Value.Type != JTokenType.Null && !contract.Types.Any(type => HostStepPlan.Matches(output.Value, type)))
                throw new InvalidOperationException(
                    $"Output '{output.Name}' of host step '{(string?)request["id"]}' must be {string.Join(" or ", contract.Types)}.");
        }
        return outputs;
    }

    /// <summary>Replaces <c>{env:NAME}</c> references; a missing variable fails rather than calling a partial URL.</summary>
    private static string Expand(string value) => Environment.Replace(value, match =>
        System.Environment.GetEnvironmentVariable(match.Groups[1].Value) is { Length: > 0 } found
            ? found
            : throw new InvalidOperationException($"Host step invocation needs environment variable {match.Groups[1].Value}."));
}
