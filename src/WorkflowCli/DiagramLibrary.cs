using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using WorkflowCore.Primitives;

namespace WorkflowCli;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class DiagramStepAttribute(string label, string description) : Attribute
{
    public string Label { get; } = label;
    public string Description { get; } = description;
}

[AttributeUsage(AttributeTargets.Property, Inherited = false)]
internal sealed class DiagramInputAttribute(string description) : Attribute
{
    public string Description { get; } = description;
}

[AttributeUsage(AttributeTargets.Property, Inherited = false)]
internal sealed class DiagramOutputAttribute(string description) : Attribute
{
    public string Description { get; } = description;
}

public static class DiagramLibrary
{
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
