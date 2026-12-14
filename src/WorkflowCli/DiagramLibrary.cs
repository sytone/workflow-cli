using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using WorkflowCore.Primitives;

namespace WorkflowCli;

/// <summary>Marks a built-in step for library discovery and supplies its user-facing description.</summary>
/// <param name="label">The shape label shown in draw.io.</param>
/// <param name="description">The explanation attached to the generated shape.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class DiagramStepAttribute(string label, string description) : Attribute
{
    /// <summary>Gets the display label, which is independent of the executable step type.</summary>
    public string Label { get; } = label;
    /// <summary>Gets the description presented with the shape's metadata.</summary>
    public string Description { get; } = description;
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

/// <summary>Generates a draw.io palette from step metadata so the library tracks available code.</summary>
public static class DiagramLibrary
{
    /// <summary>Discovers annotated steps and supported primitives in a stable order for reproducible libraries.</summary>
    public static string Generate()
    {
        var builtIns = typeof(DiagramLibrary).Assembly.GetTypes()
            .Select(type => (Type: type, Metadata: type.GetCustomAttribute<DiagramStepAttribute>()))
            .Where(item => item.Metadata is not null && item.Type.IsClass && !item.Type.IsAbstract)
            .Select(item => (item.Type, Metadata: item.Metadata!));
        var primitives = new (Type Type, DiagramStepAttribute Metadata)[]
        {
            (typeof(Delay), new("Delay", "Wait before continuing.")),
            (typeof(Foreach), new("For each", "Run a branch for each collection item.")),
            (typeof(If), new("If", "Run a branch when the condition is true.")),
            (typeof(Sequence), new("Sequence", "Run nested branches.")),
            (typeof(While), new("While", "Repeat a branch while the condition is true."))
        };
        var entries = builtIns.Concat(primitives)
            .OrderBy(item => item.Type.FullName, StringComparer.Ordinal)
            .Select(item => CreateEntry(item.Type, item.Metadata))
            .ToArray();

        return new XElement("mxlibrary", JsonSerializer.Serialize(entries))
            .ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Creates an editable draw.io shape carrying the executable type and binding metadata.</summary>
    private static object CreateEntry(Type type, DiagramStepAttribute metadata)
    {
        var shape = new XElement("object",
            new XAttribute("id", "2"),
            new XAttribute("label", metadata.Label),
            new XAttribute("workflowKind", "step"),
            new XAttribute("workflowType", $"{type.FullName}, {type.Assembly.GetName().Name}"),
            new XAttribute("workflowProperties", "{}"),
            new XAttribute("workflowInputs", "{}"),
            new XAttribute("workflowOutputs", "{}"),
            new XAttribute("workflowDescription", metadata.Description),
            new XAttribute("workflowInputMetadata", PropertyMetadata<DiagramInputAttribute>(type, a => a.Description)),
            new XAttribute("workflowOutputMetadata", PropertyMetadata<DiagramOutputAttribute>(type, a => a.Description)),
            new XElement("mxCell",
                new XAttribute("style", "rounded=1;whiteSpace=wrap;html=0;"),
                new XAttribute("vertex", "1"),
                new XAttribute("parent", "1"),
                new XElement("mxGeometry",
                    new XAttribute("width", "160"),
                    new XAttribute("height", "60"),
                    new XAttribute("as", "geometry"))));
        if (type == typeof(If) || type == typeof(While) || type == typeof(Foreach) || type == typeof(Sequence))
            shape.SetAttributeValue("workflowBranches", "1");
        var model = new XElement("mxGraphModel",
            new XElement("root",
                new XElement("mxCell", new XAttribute("id", "0")),
                new XElement("mxCell", new XAttribute("id", "1"), new XAttribute("parent", "0")),
                shape));

        return new { xml = model.ToString(SaveOptions.DisableFormatting), w = 160, h = 60, title = metadata.Label };
    }

    /// <summary>Serializes input or output guidance, reflecting primitive inputs that cannot carry local attributes.</summary>
    private static string PropertyMetadata<T>(Type type, Func<T, string> description) where T : Attribute
    {
        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(property => (property.Name, Attribute: property.GetCustomAttribute<T>()))
            .Where(property => property.Attribute is not null)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToDictionary(property => property.Name, property => description(property.Attribute!), StringComparer.Ordinal);
        if (type.Assembly != typeof(DiagramLibrary).Assembly && typeof(T) == typeof(DiagramInputAttribute))
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(property => property.SetMethod?.IsPublic == true).OrderBy(property => property.Name, StringComparer.Ordinal))
                properties.Add(property.Name, $"Workflow Core {property.PropertyType.Name} input.");
        return JsonSerializer.Serialize(properties);
    }
}
