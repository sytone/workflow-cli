using System.Reflection;
using WorkflowCore.Primitives;

namespace WorkflowCli;

/// <summary>Marks a built-in step for shared catalog discovery and supplies editor and agent documentation.</summary>
/// <param name="label">The shape label shown in draw.io.</param>
/// <param name="description">The explanation attached to the generated shape.</param>
/// <param name="controlFlow">The container behavior used to describe its branches, if known.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class DiagramStepAttribute(string label, string description, string? controlFlow = null) : Attribute
{
    /// <summary>Gets the display label, which is independent of the executable step type.</summary>
    public string Label { get; } = label;
    /// <summary>Gets the description presented with the shape's metadata.</summary>
    public string Description { get; } = description;
    /// <summary>Gets the known control-flow behavior without requiring editors to identify framework types.</summary>
    public string? ControlFlow { get; } = controlFlow;
    /// <summary>Gets or sets Markdown guidance describing when to use the step, configuration constraints, and side effects.</summary>
    public string Guidance { get; set; } = "";
    /// <summary>Gets or sets a JSON step fragment whose Id and StepType are supplied from the reflected type.</summary>
    public string Example { get; set; } = "";
}

/// <summary>Marks a workflow-bindable input so the diagram library can describe it.</summary>
/// <param name="description">The input's meaning and any relevant constraint.</param>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
internal sealed class DiagramInputAttribute(string description) : Attribute
{
    /// <summary>Gets the input guidance embedded in generated shape metadata.</summary>
    public string Description { get; } = description;
}

/// <summary>Marks a step result so the diagram library can describe available output bindings.</summary>
/// <param name="description">The result's meaning for downstream workflow steps.</param>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
internal sealed class DiagramOutputAttribute(string description) : Attribute
{
    /// <summary>Gets the output guidance embedded in generated shape metadata.</summary>
    public string Description { get; } = description;
}

/// <summary>Shares reflected step metadata across workflow previews and visual editors.</summary>
internal static class StepCatalog
{
    /// <summary>Gets annotated built-in steps and supported framework primitives in a stable order.</summary>
    internal static IReadOnlyList<(Type Type, DiagramStepAttribute Metadata)> Steps { get; } = Discover();

    /// <summary>Identifies primitives with nested branches for both diagram and editor templates.</summary>
    internal static bool SupportsBranches(Type type) =>
        Steps.Any(item => item.Type == type && item.Metadata.ControlFlow is "if" or "while" or "foreach" or "sequence");

    /// <summary>Discovers binding guidance, including writable inputs of external Workflow Core primitives.</summary>
    internal static IReadOnlyDictionary<string, string> PropertyMetadata<T>(Type type, Func<T, string> description) where T : Attribute
    {
        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(property => (property.Name, Attribute: property.GetCustomAttribute<T>()))
            .Where(property => property.Attribute is not null)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToDictionary(property => property.Name, property => description(property.Attribute!), StringComparer.Ordinal);
        if (type.Assembly != typeof(StepCatalog).Assembly && typeof(T) == typeof(DiagramInputAttribute))
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(property => property.SetMethod?.IsPublic == true).OrderBy(property => property.Name, StringComparer.Ordinal))
                properties.Add(property.Name, $"Workflow Core {property.PropertyType.Name} input.");
        return properties;
    }

    /// <summary>Discovers local step attributes and supplies metadata for framework types that cannot be annotated.</summary>
    private static IReadOnlyList<(Type Type, DiagramStepAttribute Metadata)> Discover()
    {
        var builtIns = typeof(StepCatalog).Assembly.GetTypes()
            .Select(type => (Type: type, Metadata: type.GetCustomAttribute<DiagramStepAttribute>()))
            .Where(item => item.Metadata is not null && item.Type.IsClass && !item.Type.IsAbstract)
            .Select(item => (item.Type, Metadata: item.Metadata!));
        var primitives = new (Type Type, DiagramStepAttribute Metadata)[]
        {
            (typeof(Delay), new("Delay", "Wait before continuing.")
            {
                Guidance = "Use for a timer between steps. Bind Period to a TimeSpan expression, such as `TimeSpan.FromSeconds(10)`, not a number of seconds. Use the durable server to retain the wake-up across restarts; standalone run must remain alive within its timeout.",
                Example = """{"Inputs":{"Period":"TimeSpan.FromSeconds(1)"}}"""
            }),
            (typeof(Decide), new("Decide", "Evaluate Expression once as an outcome of any type; SelectNextStep conditions choose the matching outgoing paths.", "decide")
            {
                Guidance = """
                    Use for multi-way selection on a text, numeric, Boolean, or other saved outcome. Add outgoing targets with SelectNextStep, for example `{"Build":"Convert.ToString(outcome) == \"build\"","Other":"Convert.ToString(outcome) != \"build\""}`.
                    Define those target steps in the same scope. Each matching predicate can run; use exclusive predicates for a single choice. There is no implicit default or else. NextStepId adds an unconditional path. Do not use Do branches. The example only produces an outcome; add routes before using it as a decision.
                    """,
                Example = """{"Inputs":{"Expression":"\"build\""}}"""
            }),
            (typeof(Foreach), new("For each", "Run all nested branches for each item; items run in parallel by default.", "foreach")
            {
                Guidance = """
                    Use for collection processing. Supply an input data array such as `{"items":["build","test"]}` for this example. Read the current item through `context.Item` inside Do.
                    RunParallel defaults to true; set its expression to `"false"` for sequential iterations. All Do branches run for each item. Avoid shared-key write races across items or branches. The parent continues after its work completes.
                    """,
                Example = """{"Inputs":{"Collection":"data[\"items\"]","RunParallel":"false"},"Do":[[{"Id":"LogItem","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"context.Item"}}]]}"""
            }),
            (typeof(If), new("If", "When true, run all nested branches; when false, skip them. There is no implicit else branch.", "if")
            {
                Guidance = "Use for optional nested work. Condition is Boolean and defaults to false. Every Do branch is a true branch; a second branch is not else. Use IfElse for paired true/false routing. NextStepId continues after true work completes or false work is skipped.",
                Example = """{"Inputs":{"Condition":"true"},"Do":[[{"Id":"TrueWork","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"Condition was true\""}}]]}"""
            }),
            (typeof(Sequence), new("Sequence", "Start all nested branches independently and wait for them; branches are not ordered.", "sequence")
            {
                Guidance = "Use to group independent Do branches and join before the parent's NextStepId. Branch array order does not serialize branches. For ordered work, use one branch containing explicitly linked steps. Avoid concurrent writes to the same data key.",
                Example = """{"Do":[[{"Id":"FirstBranch","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"First independent branch\""}}],[{"Id":"SecondBranch","StepType":"WorkflowCli.Steps.Log, WorkflowCli","Inputs":{"Message":"\"Second independent branch\""}}]]}"""
            }),
            (typeof(While), new("While", "Repeat all nested branches while the condition is true.", "while")
            {
                Guidance = """
                    Use for repeated nested work with a reachable exit. Condition is Boolean and defaults to false. The example requires input `{"pending":"pending"}` and clears that state inside its branch. Do branches run as a group each iteration, not as ordered slots. Use explicit links within a branch. Keep prototypes bounded by the run timeout.
                    """,
                Example = """{"Inputs":{"Condition":"string(data[\"pending\"]) == \"pending\""},"Do":[[{"Id":"Complete","StepType":"WorkflowCli.Steps.SetText, WorkflowCli","Inputs":{"Value":"\"complete\""},"Outputs":{"pending":"step.Result"}}]]}"""
            })
        };
        return builtIns.Concat(primitives)
            .OrderBy(item => item.Type.FullName, StringComparer.Ordinal)
            .ToArray();
    }
}
