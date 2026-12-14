using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WorkflowCli;

/// <summary>Converts workflow JSON and versioned draw.io graphs without deriving execution from visual styling.</summary>
public static class WorkflowDiagram
{
    private const int MaxCharacters = 16 * 1024 * 1024;
    private static readonly string[] StepFields =
        ["Id", "StepType", "Inputs", "Outputs", "NextStepId", "SelectNextStep", "Do"];

    /// <summary>Creates an empty, versioned diagram so users can author a workflow with the generated library.</summary>
    public static string New(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Workflow ID cannot be empty.");
        return SerializeDocument(CreateDocument(new JObject { ["Id"] = id, ["Version"] = 1 }, new XElement("root")));
    }

    /// <summary>Maps workflow steps, ordering, branches, and conditions into deterministic draw.io metadata.</summary>
    public static string Export(string json)
    {
        var workflow = ParseObject(json, "workflow");
        if (workflow["Steps"] is not JArray steps || steps.Count == 0)
            throw new ArgumentException("Workflow must contain a non-empty Steps array.");
        var properties = (JObject)workflow.DeepClone();
        properties.Remove("Steps");
        ValidateWorkflow(properties);

        var root = new XElement("root");
        var nodes = new Dictionary<string, string>(StringComparer.Ordinal);
        var edges = new List<(string Source, string Target, string Kind, JToken? Condition, int Order)>();
        var nextCell = 0;
        AddSteps(steps, null, 0);
        foreach (var edge in edges)
        {
            if (!nodes.TryGetValue(edge.Target, out var target))
                throw new ArgumentException($"Step '{edge.Source}' references missing step '{edge.Target}'.");
            var cell = new XElement("mxCell",
                new XAttribute("edge", "1"), new XAttribute("parent", "1"),
                new XAttribute("source", nodes[edge.Source]), new XAttribute("target", target),
                new XAttribute("style", "edgeStyle=orthogonalEdgeStyle;endArrow=block;html=1;"),
                new XElement("mxGeometry", new XAttribute("relative", "1"), new XAttribute("as", "geometry")));
            var wrapper = new XElement("object",
                new XAttribute("id", $"e{++nextCell}"),
                new XAttribute("workflowKind", edge.Kind),
                new XAttribute("workflowOrder", edge.Order), cell);
            if (edge.Condition is not null)
                wrapper.SetAttributeValue("workflowCondition", Compact(edge.Condition));
            root.Add(wrapper);
        }
        return SerializeDocument(CreateDocument(properties, root));

        // Flatten nested scopes into shapes while retaining their parent and branch for reconstruction.
        void AddSteps(JArray list, string? parent, int branch)
        {
            if (list.Count > 10001)
                throw new ArgumentException("A workflow scope cannot contain more than 10001 steps.");
            for (var index = 0; index < list.Count; index++)
            {
                if (list[index] is not JObject step)
                    throw new ArgumentException("Every step must be an object.");
                var id = RequiredString(step["Id"], "Step Id");
                var type = RequiredString(step["StepType"], $"Step '{id}' StepType");
                var cellId = $"s{++nextCell}";
                if (!nodes.TryAdd(id, cellId))
                    throw new ArgumentException($"Duplicate step ID '{id}'.");

                var extra = (JObject)step.DeepClone();
                foreach (var field in StepFields)
                    extra.Remove(field);
                var wrapper = new XElement("object",
                    new XAttribute("id", cellId), new XAttribute("label", id),
                    new XAttribute("workflowKind", "step"),
                    new XAttribute("workflowId", id),
                    new XAttribute("workflowType", type),
                    new XAttribute("workflowOrder", index),
                    new XAttribute("workflowProperties", Compact(extra)));
                if (parent is not null)
                {
                    wrapper.SetAttributeValue("workflowParent", parent);
                    wrapper.SetAttributeValue("workflowBranch", branch);
                }
                foreach (var field in new[] { "Inputs", "Outputs" })
                {
                    if (step.TryGetValue(field, out var value))
                    {
                        if (value is not JObject)
                            throw new ArgumentException($"Step '{id}' {field} must be an object.");
                        wrapper.SetAttributeValue($"workflow{field}", Compact(value));
                    }
                }
                if (step.TryGetValue("NextStepId", out var next))
                    edges.Add((id, RequiredString(next, $"Step '{id}' NextStepId"), "next", null, 0));
                if (step.TryGetValue("SelectNextStep", out var select))
                {
                    if (select is not JObject choices)
                        throw new ArgumentException($"Step '{id}' SelectNextStep must be an object.");
                    if (choices.Count > 10001)
                        throw new ArgumentException($"Step '{id}' has too many conditional connectors.");
                    wrapper.SetAttributeValue("workflowSelect", "true");
                    var choiceIndex = 0;
                    foreach (var choice in choices.Properties())
                        edges.Add((id, choice.Name, "select", choice.Value.DeepClone(), choiceIndex++));
                }
                if (step.TryGetValue("Do", out var nested))
                {
                    if (nested is not JArray branches)
                        throw new ArgumentException($"Step '{id}' Do must be an array of arrays.");
                    if (branches.Count > 10000)
                        throw new ArgumentException($"Step '{id}' has too many branches.");
                    wrapper.SetAttributeValue("workflowBranches", branches.Count);
                    for (var i = 0; i < branches.Count; i++)
                        if (branches[i] is not JArray)
                            throw new ArgumentException($"Step '{id}' branch {i} must be an array.");
                }
                var position = nodes.Count - 1;
                wrapper.Add(new XElement("mxCell", new XAttribute("vertex", "1"), new XAttribute("parent", "1"),
                    new XAttribute("style", "rounded=1;whiteSpace=wrap;html=1;"),
                    new XElement("mxGeometry", new XAttribute("x", 80 + position % 5 * 200),
                        new XAttribute("y", 80 + position / 5 * 100), new XAttribute("width", "150"),
                        new XAttribute("height", "60"), new XAttribute("as", "geometry"))));
                root.Add(wrapper);
                if (step["Do"] is JArray childBranches)
                    for (var i = 0; i < childBranches.Count; i++)
                        AddSteps((JArray)childBranches[i]!, id, i);
            }
        }
    }

    /// <summary>Reconstructs workflow JSON from marked shapes and edges, rejecting ambiguous or invalid graphs.</summary>
    public static string Import(string xml)
    {
        var document = ReadXml(xml);
        if (document.Root?.Name.LocalName != "mxfile")
            throw new ArgumentException("Expected a draw.io mxfile document.");
        var pages = document.Root.Elements("diagram").ToList();
        if (pages.Count != 1)
            throw new ArgumentException("A workflow diagram must contain exactly one page.");
        var graph = pages[0].Element("mxGraphModel");
        if (graph is null)
        {
            var compressed = pages[0].Value.Trim();
            if (compressed.Length == 0)
                throw new ArgumentException("The diagram page has no graph.");
            graph = ReadXml(Decompress(compressed)).Root;
        }
        var root = graph?.Name.LocalName == "mxGraphModel" ? graph.Element("root") : null;
        if (root is null)
            throw new ArgumentException("The diagram has no graph root.");

        var elements = root.Descendants("mxCell").Select((cell, index) =>
        {
            var owner = cell.Parent?.Name.LocalName is "object" or "UserObject" ? cell.Parent : cell;
            return (Cell: cell, Owner: owner!, Index: index, Id: (string?)owner!.Attribute("id"));
        }).ToList();
        var duplicateCell = elements.Where(x => !string.IsNullOrEmpty(x.Id))
            .GroupBy(x => x.Id!, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicateCell is not null)
            throw new ArgumentException($"Duplicate draw.io cell ID '{duplicateCell.Key}'.");
        foreach (var element in elements)
        {
            var kind = (string?)element.Owner.Attribute("workflowKind");
            if (kind is not (null or "" or "workflow" or "step" or "next" or "select"))
                throw new ArgumentException($"Cell '{element.Id}' has unsupported workflowKind '{kind}'.");
            if (kind is "next" or "select" && (string?)element.Cell.Attribute("edge") != "1")
                throw new ArgumentException($"Connector '{element.Id}' must be an edge.");
        }
        var headers = elements.Where(x => (string?)x.Owner.Attribute("workflowKind") == "workflow").ToList();
        if (headers.Count != 1)
            throw new ArgumentException("Diagram must contain exactly one workflow metadata object. Start with 'diagram new' or 'diagram export'.");
        var header = headers[0].Owner;
        if ((string?)header.Attribute("workflowSchema") != "1")
            throw new ArgumentException("Unsupported or missing workflow diagram schema version.");
        var workflow = ParseObject((string?)header.Attribute("workflowProperties") ?? "", "workflow properties");
        if (workflow.ContainsKey("Steps"))
            throw new ArgumentException("Workflow properties must not contain Steps.");
        ValidateWorkflow(workflow);

        var steps = new List<DiagramStep>();
        var byCell = new Dictionary<string, DiagramStep>(StringComparer.Ordinal);
        var byId = new Dictionary<string, DiagramStep>(StringComparer.Ordinal);
        foreach (var element in elements.Where(x => (string?)x.Owner.Attribute("workflowKind") == "step"))
        {
            var cellId = RequiredString(element.Id, "draw.io step cell ID");
            if ((string?)element.Cell.Attribute("vertex") != "1")
                throw new ArgumentException($"Step '{cellId}' must be a shape.");
            var id = (string?)element.Owner.Attribute("workflowId");
            if (string.IsNullOrWhiteSpace(id))
                id = cellId;
            var type = RequiredString((string?)element.Owner.Attribute("workflowType"), $"Step '{id}' workflowType");
            var data = ParseObject((string?)element.Owner.Attribute("workflowProperties") ?? "{}", $"step '{id}' properties");
            foreach (var field in StepFields)
                if (data.ContainsKey(field))
                    throw new ArgumentException($"Step '{id}' properties must not contain '{field}'.");
            data["Id"] = id;
            data["StepType"] = type;
            foreach (var field in new[] { "Inputs", "Outputs" })
                if (element.Owner.Attribute($"workflow{field}") is { } attribute)
                    data[field] = ParseObject(attribute.Value, $"step '{id}' {field}");
            var parent = (string?)element.Owner.Attribute("workflowParent");
            var branch = OptionalNumber(element.Owner, "workflowBranch", 0);
            var branches = element.Owner.Attribute("workflowBranches") is null
                ? (int?)null : OptionalNumber(element.Owner, "workflowBranches", 0);
            var selectFlag = (string?)element.Owner.Attribute("workflowSelect");
            if (selectFlag is not (null or "true" or "false"))
                throw new ArgumentException($"Step '{id}' workflowSelect must be true or false.");
            var step = new DiagramStep(id, data, parent, branch, branches,
                OptionalNumber(element.Owner, "workflowOrder", int.MaxValue), element.Index,
                selectFlag == "true");
            if (!byId.TryAdd(id, step))
                throw new ArgumentException($"Duplicate step ID '{id}'.");
            byCell.Add(cellId, step);
            steps.Add(step);
        }
        if (steps.Count == 0)
            throw new ArgumentException("Diagram must contain at least one workflow step.");

        foreach (var element in elements.Where(x => (string?)x.Cell.Attribute("edge") == "1"))
        {
            var sourceId = (string?)element.Cell.Attribute("source");
            var targetId = (string?)element.Cell.Attribute("target");
            var source = sourceId is null ? null : byCell.GetValueOrDefault(sourceId);
            var target = targetId is null ? null : byCell.GetValueOrDefault(targetId);
            var kind = (string?)element.Owner.Attribute("workflowKind");
            if (source is null && target is null && kind is not ("next" or "select"))
                continue;
            if (source is null)
                throw new ArgumentException($"Connector '{element.Id}' has a missing or non-workflow source.");
            if (target is null)
                throw new ArgumentException($"Connector '{element.Id}' has a missing or non-workflow target.");
            if (kind is null or "" or "next")
            {
                if (source.Data.ContainsKey("NextStepId"))
                    throw new ArgumentException($"Step '{source.Id}' has multiple next connectors; mark conditional connectors explicitly.");
                source.Data["NextStepId"] = target.Id;
            }
            else if (kind == "select")
            {
                var condition = (string?)element.Owner.Attribute("workflowCondition")
                    ?? throw new ArgumentException($"Conditional connector '{element.Id}' needs workflowCondition.");
                source.Choices.Add((target.Id, ParseToken(condition, $"connector '{element.Id}' condition"),
                    OptionalNumber(element.Owner, "workflowOrder", int.MaxValue), element.Index));
            }
            else
                throw new ArgumentException($"Connector '{element.Id}' has unsupported workflowKind '{kind}'.");
        }

        foreach (var step in steps)
        {
            if (step.Choices.Count > 0 || step.HasSelect)
            {
                var choices = new JObject();
                if (step.Choices.Where(x => x.Order != int.MaxValue).GroupBy(x => x.Order).Any(g => g.Count() > 1))
                    throw new ArgumentException($"Step '{step.Id}' has duplicate conditional connector ordering.");
                foreach (var (target, condition, _, _) in step.Choices.OrderBy(x => x.Order).ThenBy(x => x.Index))
                {
                    if (choices.ContainsKey(target))
                        throw new ArgumentException($"Step '{step.Id}' has multiple conditional connectors to '{target}'.");
                    choices.Add(target, condition);
                }
                step.Data["SelectNextStep"] = choices;
            }
            if (step.Parent is not null &&
                (!byId.TryGetValue(step.Parent, out var parent) || parent.Branches is null || step.Branch >= parent.Branches))
                throw new ArgumentException($"Step '{step.Id}' has an invalid parent or branch.");
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        // Rebuild each nested scope in its recorded order and detect unreachable or cyclic parents.
        JArray Build(string? parent, int branch)
        {
            var result = new JArray();
            var members = steps.Where(x => x.Parent == parent && (parent is null || x.Branch == branch))
                .OrderBy(x => x.Order).ThenBy(x => x.Index).ToList();
            if (members.Where(x => x.Order != int.MaxValue).GroupBy(x => x.Order).Any(g => g.Count() > 1))
                throw new ArgumentException("Step ordering contains duplicate workflowOrder values in the same scope.");
            foreach (var step in members)
            {
                if (!visited.Add(step.Id))
                    throw new ArgumentException($"Step '{step.Id}' has a cyclic parent scope.");
                if (step.Branches is int count)
                {
                    var branches = new JArray();
                    for (var i = 0; i < count; i++)
                        branches.Add(Build(step.Id, i));
                    step.Data["Do"] = branches;
                }
                result.Add(step.Data);
            }
            return result;
        }
        workflow["Steps"] = Build(null, 0);
        if (visited.Count != steps.Count)
            throw new ArgumentException("Diagram contains unreachable or cyclic nested step scopes.");
        return workflow.ToString(Newtonsoft.Json.Formatting.Indented);
    }

    /// <summary>Wraps graph cells and workflow metadata in the single-page format understood by draw.io.</summary>
    private static XDocument CreateDocument(JObject properties, XElement root)
    {
        root.AddFirst(new XElement("mxCell", new XAttribute("id", "1"), new XAttribute("parent", "0")));
        root.AddFirst(new XElement("mxCell", new XAttribute("id", "0")));
        root.Add(new XElement("object", new XAttribute("id", "workflow-metadata"),
            new XAttribute("label", "Workflow metadata"), new XAttribute("workflowKind", "workflow"),
            new XAttribute("workflowSchema", "1"), new XAttribute("workflowProperties", Compact(properties)),
            new XElement("mxCell", new XAttribute("vertex", "1"), new XAttribute("parent", "1"),
                new XAttribute("style", "shape=note;whiteSpace=wrap;html=1;"),
                new XElement("mxGeometry", new XAttribute("x", "20"), new XAttribute("y", "10"),
                    new XAttribute("width", "150"), new XAttribute("height", "40"), new XAttribute("as", "geometry")))));
        return new XDocument(new XElement("mxfile", new XAttribute("host", "workflow-cli"),
            new XElement("diagram", new XAttribute("id", "workflow"), new XAttribute("name", "Workflow"),
                new XElement("mxGraphModel", root))));
    }

    /// <summary>Serializes a diagram within the same size bound imposed on imported XML.</summary>
    private static string SerializeDocument(XDocument document)
    {
        var result = document.ToString();
        if (result.Length > MaxCharacters)
            throw new ArgumentException("Diagram exceeds the maximum allowed size.");
        return result;
    }

    /// <summary>Parses bounded XML with DTDs and external entity resolution disabled.</summary>
    private static XDocument ReadXml(string xml)
    {
        if (xml.Length > MaxCharacters)
            throw new ArgumentException("Diagram exceeds the maximum allowed size.");
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxCharacters };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        return XDocument.Load(reader);
    }

    /// <summary>Decodes a draw.io compressed page while limiting decompressed size.</summary>
    private static string Decompress(string compressed)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(compressed); }
        catch (FormatException ex) { throw new ArgumentException("Diagram page is not valid base64.", ex); }
        using var input = new MemoryStream(bytes);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = deflate.Read(buffer)) > 0)
        {
            if (output.Length + read > MaxCharacters)
                throw new ArgumentException("Decompressed diagram exceeds the maximum allowed size.");
            output.Write(buffer, 0, read);
        }
        return Uri.UnescapeDataString(Encoding.UTF8.GetString(output.ToArray()));
    }

    /// <summary>Requires object-shaped metadata so unexpected JSON shapes fail with context.</summary>
    private static JObject ParseObject(string json, string context) =>
        ParseToken(json, context) as JObject ?? throw new ArgumentException($"{context} must be a JSON object.");

    /// <summary>Parses strict JSON and checks numeric precision to prevent lossy workflow round trips.</summary>
    private static JToken ParseToken(string json, string context)
    {
        try
        {
            using var reader = new JsonTextReader(new StringReader(json))
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Decimal
            };
            var token = JToken.ReadFrom(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read())
                throw new ArgumentException($"{context} contains extra JSON content.");
            using var original = System.Text.Json.JsonDocument.Parse(json);
            CheckNumbers(original.RootElement, token, context);
            return token;
        }
        catch (JsonException ex) { throw new ArgumentException($"Invalid JSON in {context}: {ex.Message}", ex); }
        catch (System.Text.Json.JsonException ex) { throw new ArgumentException($"Invalid JSON in {context}: {ex.Message}", ex); }
    }

    /// <summary>Compares parsed decimal values to their original spelling to detect precision loss.</summary>
    private static void CheckNumbers(System.Text.Json.JsonElement original, JToken token, string context)
    {
        switch (original.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                foreach (var property in original.EnumerateObject())
                    CheckNumbers(property.Value, token[property.Name]!, context);
                break;
            case System.Text.Json.JsonValueKind.Array:
                var index = 0;
                foreach (var item in original.EnumerateArray())
                    CheckNumbers(item, token[index++]!, context);
                break;
            case System.Text.Json.JsonValueKind.Number:
                var raw = original.GetRawText();
                if (raw.IndexOfAny(['.', 'e', 'E']) >= 0 &&
                    NormalizeNumber(raw) != NormalizeNumber(Compact(token)))
                    throw new ArgumentException($"{context} contains a number that cannot be preserved exactly.");
                break;
        }
    }

    /// <summary>Normalizes a JSON number into digits and exponent for exact value comparison.</summary>
    private static (string Digits, BigInteger Exponent) NormalizeNumber(string value)
    {
        if (value.Length > 1024)
            throw new ArgumentException("A JSON number exceeds the maximum supported length.");
        var exponentPosition = value.IndexOfAny(['e', 'E']);
        var mantissa = exponentPosition < 0 ? value : value[..exponentPosition];
        var exponent = exponentPosition < 0 ? BigInteger.Zero :
            BigInteger.Parse(value[(exponentPosition + 1)..], CultureInfo.InvariantCulture);
        var dot = mantissa.IndexOf('.');
        if (dot >= 0)
            exponent -= mantissa.Length - dot - 1;
        var negative = mantissa.StartsWith("-", StringComparison.Ordinal);
        var digits = mantissa.TrimStart('-').Replace(".", "", StringComparison.Ordinal).TrimStart('0');
        if (digits.Length == 0)
            return ("0", BigInteger.Zero);
        var length = digits.Length;
        digits = digits.TrimEnd('0');
        exponent += length - digits.Length;
        return (negative ? "-" + digits : digits, exponent);
    }

    /// <summary>Serializes metadata without formatting so it fits consistently in XML attributes.</summary>
    private static string Compact(JToken token) => token.ToString(Newtonsoft.Json.Formatting.None);
    /// <summary>Requires a JSON string before validating a workflow identifier or type.</summary>
    private static string RequiredString(JToken? value, string name) =>
        value?.Type == JTokenType.String ? RequiredString(value.Value<string>(), name) : throw new ArgumentException($"{name} must be a non-empty string.");
    /// <summary>Rejects blank metadata values whose absence would make workflow semantics ambiguous.</summary>
    private static string RequiredString(string? value, string name) =>
        !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException($"{name} must be a non-empty string.");

    /// <summary>Reads bounded ordering or branch metadata, using the supplied fallback when absent.</summary>
    private static int OptionalNumber(XElement element, string name, int fallback)
    {
        var value = (string?)element.Attribute(name);
        if (value is null)
            return fallback;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) || result < 0 || result > 10000)
            throw new ArgumentException($"{name} must be an integer between 0 and 10000.");
        return result;
    }

    /// <summary>Requires a workflow ID and positive version before exporting or importing a definition.</summary>
    private static void ValidateWorkflow(JObject properties)
    {
        RequiredString(properties["Id"], "Workflow Id");
        if (properties["Version"]?.Type != JTokenType.Integer || properties["Version"]!.Value<long>() is < 1 or > int.MaxValue)
            throw new ArgumentException("Workflow Version must be a positive integer.");
    }

    /// <summary>Tracks a parsed shape and its scope until the original workflow hierarchy can be rebuilt.</summary>
    /// <param name="Id">Stable workflow step ID, independent of the visual cell ID.</param>
    /// <param name="Data">The step's non-edge JSON fields and reconstructed bindings.</param>
    /// <param name="Parent">The enclosing step ID, or null for a top-level step.</param>
    /// <param name="Branch">The zero-based index of the enclosing branch.</param>
    /// <param name="Branches">The number of child branches, or null when no Do field exists.</param>
    /// <param name="Order">Explicit step order within the scope, when provided.</param>
    /// <param name="Index">Original cell index used to order shapes without explicit order.</param>
    /// <param name="HasSelect">Whether an empty conditional selection must also be preserved.</param>
    private sealed record DiagramStep(string Id, JObject Data, string? Parent, int Branch, int? Branches,
        int Order, int Index, bool HasSelect)
    {
        /// <summary>Gets conditional edges until they can be ordered and written as SelectNextStep.</summary>
        public List<(string Target, JToken Condition, int Order, int Index)> Choices { get; } = [];
    }
}
