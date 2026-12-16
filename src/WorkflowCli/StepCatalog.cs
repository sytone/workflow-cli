using System.Reflection;
using WorkflowCore.Primitives;

namespace WorkflowCli;

/// <summary>Marks a built-in step for library discovery and supplies its user-facing description.</summary>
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
            (typeof(Delay), new("Delay", "Wait before continuing.")),
            (typeof(Decide), new("Decide", "Evaluate Expression once as an outcome of any type; SelectNextStep conditions choose the matching outgoing paths.", "decide")),
            (typeof(Foreach), new("For each", "Run all nested branches for each item; items run in parallel by default.", "foreach")),
            (typeof(If), new("If", "When true, run all nested branches; when false, skip them. There is no implicit else branch.", "if")),
            (typeof(Sequence), new("Sequence", "Start all nested branches independently and wait for them; branches are not ordered.", "sequence")),
            (typeof(While), new("While", "Repeat all nested branches while the condition is true.", "while"))
        };
        return builtIns.Concat(primitives)
            .OrderBy(item => item.Type.FullName, StringComparer.Ordinal)
            .ToArray();
    }
}
