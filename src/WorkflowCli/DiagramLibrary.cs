using System.Text.Json;
using System.Xml.Linq;

namespace WorkflowCli;

/// <summary>Generates a draw.io palette from step metadata so the library tracks available code.</summary>
public static class DiagramLibrary
{
    /// <summary>Discovers annotated steps and supported primitives in a stable order for reproducible libraries.</summary>
    public static string Generate()
    {
        var entries = StepCatalog.Steps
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
            new XAttribute("workflowInputMetadata", JsonSerializer.Serialize(StepCatalog.PropertyMetadata<DiagramInputAttribute>(type, a => a.Description))),
            new XAttribute("workflowOutputMetadata", JsonSerializer.Serialize(StepCatalog.PropertyMetadata<DiagramOutputAttribute>(type, a => a.Description))),
            new XElement("mxCell",
                new XAttribute("style", "rounded=1;whiteSpace=wrap;html=0;"),
                new XAttribute("vertex", "1"),
                new XAttribute("parent", "1"),
                new XElement("mxGeometry",
                    new XAttribute("width", "160"),
                    new XAttribute("height", "60"),
                    new XAttribute("as", "geometry"))));
        if (StepCatalog.SupportsBranches(type))
            shape.SetAttributeValue("workflowBranches", "1");
        var model = new XElement("mxGraphModel",
            new XElement("root",
                new XElement("mxCell", new XAttribute("id", "0")),
                new XElement("mxCell", new XAttribute("id", "1"), new XAttribute("parent", "0")),
                shape));

        return new { xml = model.ToString(SaveOptions.DisableFormatting), w = 160, h = 60, title = metadata.Label };
    }

}
