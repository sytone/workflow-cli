using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WorkflowCli;
using WorkflowCore.Models;

namespace WorkflowCli.Tests;

/// <summary>Tests the draw.io conversion contract and generated library through real workflow execution.</summary>
public sealed class DiagramTests
{
    /// <summary>Checks nested branches, conditions, and additional metadata survive deterministic round trips.</summary>
    [Fact]
    public void RoundTripsDefinitionsIncludingNestedBranchesAndConditions()
    {
        const string workflow = """
            {"Id":"Example","Version":1,"Description":"keep me","Extra":{"a":[1,2]},
             "Steps":[
               {"Id":"Choice","StepType":"WorkflowCli.Steps.Log, WorkflowCli",
                "Inputs":{"Message":"\"choose\""},"SelectNextStep":{"Left":"data[\"x\"] == 1","Right":"true"},
                "Do":[[{"Id":"Child","StepType":"WorkflowCli.Steps.SetText, WorkflowCli",
                        "Inputs":{"Value":"\"child\""},"Outputs":{"x":"step.Result"}}],[]]},
               {"Id":"Left","StepType":"WorkflowCli.Steps.Log, WorkflowCli","NextStepId":"Right"},
               {"Id":"Right","StepType":"WorkflowCli.Steps.Log, WorkflowCli"}]}
            """;

        var diagram = WorkflowDiagram.Export(workflow);
        var roundTrip = WorkflowDiagram.Import(diagram);
        Assert.True(JToken.DeepEquals(JToken.Parse(workflow), JToken.Parse(roundTrip)), roundTrip);
        Assert.Equal(diagram, WorkflowDiagram.Export(workflow));
    }

    /// <summary>Verifies newly drawn untyped connectors become sequential workflow links.</summary>
    [Fact]
    public void ImportsNewShapesAndOrdinaryConnectors()
    {
        var xml = XDocument.Parse(WorkflowDiagram.New("Example"));
        var root = xml.Descendants("root").Single();
        root.Add(Step("a", "Log"), Step("b", "SetText"),
            new XElement("mxCell", new XAttribute("id", "edge"), new XAttribute("edge", "1"),
                new XAttribute("source", "a"), new XAttribute("target", "b")));

        var result = JObject.Parse(WorkflowDiagram.Import(xml.ToString()));
        Assert.Equal("b", (string?)result["Steps"]![0]!["NextStepId"]);
        Assert.Equal("a", (string?)result["Steps"]![0]!["Id"]);
    }

    /// <summary>Ensures ambiguous or disconnected workflow edges are rejected rather than guessed.</summary>
    [Fact]
    public void RejectsAmbiguousAndDanglingConnectors()
    {
        var xml = XDocument.Parse(WorkflowDiagram.New("Example"));
        var root = xml.Descendants("root").Single();
        root.Add(Step("a", "Log"), Step("b", "Log"), Step("c", "Log"),
            Edge("e1", "a", "b"), Edge("e2", "a", "c"));
        Assert.Contains("multiple", Assert.Throws<ArgumentException>(() => WorkflowDiagram.Import(xml.ToString())).Message,
            StringComparison.OrdinalIgnoreCase);
        root.Elements("mxCell").Single(e => (string?)e.Attribute("id") == "e2").SetAttributeValue("target", "missing");
        Assert.Contains("target", Assert.Throws<ArgumentException>(() => WorkflowDiagram.Import(xml.ToString())).Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Rejects duplicate workflow identities and XML entity declarations before conversion.</summary>
    [Fact]
    public void RejectsDuplicateStepIdsAndUnsafeXml()
    {
        var xml = XDocument.Parse(WorkflowDiagram.New("Example"));
        var root = xml.Descendants("root").Single();
        var a = Step("a", "Log");
        var b = Step("b", "Log");
        a.SetAttributeValue("workflowId", "duplicate");
        b.SetAttributeValue("workflowId", "duplicate");
        root.Add(a, b);
        Assert.Contains("duplicate", Assert.Throws<ArgumentException>(() => WorkflowDiagram.Import(xml.ToString())).Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.ThrowsAny<Exception>(() => WorkflowDiagram.Import("<!DOCTYPE x [<!ENTITY a SYSTEM 'file:///secret'>]><mxfile>&a;</mxfile>"));
    }

    /// <summary>Checks draw.io's compressed page encoding imports with unchanged workflow semantics.</summary>
    [Fact]
    public void ReadsCompressedDrawIoPages()
    {
        const string workflow = """{"Id":"Compressed","Version":1,"Steps":[{"Id":"Log","StepType":"WorkflowCli.Steps.Log, WorkflowCli"}]}""";
        var document = XDocument.Parse(WorkflowDiagram.Export(workflow));
        var page = document.Descendants("diagram").Single();
        var model = page.Element("mxGraphModel")!.ToString(SaveOptions.DisableFormatting);
        using var buffer = new MemoryStream();
        using (var compressor = new DeflateStream(buffer, CompressionMode.Compress, leaveOpen: true))
        {
            var bytes = Encoding.UTF8.GetBytes(Uri.EscapeDataString(model));
            compressor.Write(bytes);
        }
        page.RemoveNodes();
        page.Value = Convert.ToBase64String(buffer.ToArray());
        Assert.True(JToken.DeepEquals(JToken.Parse(workflow), JToken.Parse(WorkflowDiagram.Import(document.ToString()))));
    }

    /// <summary>Prevents decimal metadata from silently losing precision during conversion.</summary>
    [Fact]
    public void PreservesDecimalMetadataOrRejectsLostPrecision()
    {
        const string workflow = """{"Id":"Decimal","Version":1,"Value":1.234567890123456789,"Steps":[{"Id":"Log","StepType":"WorkflowCli.Steps.Log, WorkflowCli"}]}""";
        var result = WorkflowDiagram.Import(WorkflowDiagram.Export(workflow));
        Assert.Contains("1.234567890123456789", result);
        var tooPrecise = workflow.Replace("1.234567890123456789", "1.23456789012345678901234567890123456789");
        Assert.Throws<ArgumentException>(() => WorkflowDiagram.Export(tooPrecise));
    }

    /// <summary>Checks library templates cover built-in steps and supported primitives and can be imported.</summary>
    [Fact]
    public void GeneratedLibraryContainsAllBuiltInStepsAndCanBeImported()
    {
        var library = XElement.Parse(DiagramLibrary.Generate());
        var entries = JArray.Parse(library.Value);
        var steps = typeof(WorkflowData).Assembly.GetTypes()
            .Where(type => type.Namespace == "WorkflowCli.Steps" && !type.IsAbstract &&
                (type.IsSubclassOf(typeof(StepBody)) || type.IsSubclassOf(typeof(StepBodyAsync))))
            .Select(type => $"{type.FullName}, {type.Assembly.GetName().Name}")
            .Order(StringComparer.Ordinal).ToArray();
        var shapes = entries.Select(entry => XDocument.Parse((string)entry["xml"]!)
            .Descendants("object").Single()).ToArray();
        var actual = shapes.Select(shape => (string)shape.Attribute("workflowType")!).ToArray();
        foreach (var step in steps)
            Assert.Contains(step, actual);
        Assert.Contains("WorkflowCore.Primitives.If, WorkflowCore", actual);
        Assert.Contains("WorkflowCore.Primitives.Foreach, WorkflowCore", actual);
        var ifShape = shapes.Single(shape => (string?)shape.Attribute("workflowType") == "WorkflowCore.Primitives.If, WorkflowCore");
        Assert.Equal("1", (string?)ifShape.Attribute("workflowBranches"));
        Assert.Contains("Condition", (string?)ifShape.Attribute("workflowInputMetadata"));
        Assert.Equal(DiagramLibrary.Generate(), DiagramLibrary.Generate());

        var diagram = XDocument.Parse(WorkflowDiagram.New("Test"));
        var shape = shapes.First(shape => ((string?)shape.Attribute("workflowType"))!.Contains(".Concat,"));
        shape.SetAttributeValue("id", "custom-step");
        diagram.Descendants("root").Single().Add(shape);
        var definition = JObject.Parse(WorkflowDiagram.Import(diagram.ToString()));
        Assert.Equal("custom-step", (string?)definition["Steps"]![0]!["Id"]);
        Assert.Equal("{}", definition["Steps"]![0]!["Inputs"]!.ToString(Formatting.None));
    }

    /// <summary>Exercises CLI library, export, validation, import, overwrite protection, and workflow execution.</summary>
    [Fact]
    public async Task CommandsExportImportAndExecuteHelloWorkflow()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-diagram-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var examples = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples"));
            var diagram = Path.Combine(directory, "hello.drawio");
            var newDiagram = Path.Combine(directory, "new.drawio");
            var output = Path.Combine(directory, "hello.json");
            var library = Path.Combine(directory, "steps.xml");
            var created = await Run("diagram", "new", newDiagram, "NewWorkflow");
            Assert.True(created.ExitCode == 0, created.Error);
            Assert.NotEqual(0, (await Run("diagram", "validate", newDiagram)).ExitCode);
            var export = await Run("diagram", "export", Path.Combine(examples, "hello.json"), diagram);
            Assert.True(export.ExitCode == 0, export.Error);
            var generated = await Run("diagram", "library", library);
            Assert.True(generated.ExitCode == 0, generated.Error);
            Assert.NotEqual(0, (await Run("diagram", "library", library)).ExitCode);
            Assert.Equal(0, (await Run("diagram", "library", library, "--force")).ExitCode);
            var validation = await Run("diagram", "validate", diagram);
            Assert.True(validation.ExitCode == 0, validation.Error);
            var imported = await Run("diagram", "import", diagram, output);
            Assert.True(imported.ExitCode == 0, imported.Error);
            Assert.Equal(0, (await Run("validate", output)).ExitCode);
            var result = await Run("run", output, "--data", Path.Combine(examples, "hello-data.json"));
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal("Hello, BotNexus", (string?)JObject.Parse(result.Output)["greeting"]);
            Assert.NotEqual(0, (await Run("diagram", "import", diagram, diagram, "--force")).ExitCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies a nested Workflow Core branch still executes after diagram conversion.</summary>
    [Fact]
    public async Task NestedControlFlowStillRunsAfterConversion()
    {
        const string workflow = """
            {"Id":"Nested","Version":1,"Steps":[
              {"Id":"If","StepType":"WorkflowCore.Primitives.If, WorkflowCore",
               "Inputs":{"Condition":"true"},"Do":[[
                 {"Id":"Set","StepType":"WorkflowCli.Steps.SetText, WorkflowCli",
                  "Inputs":{"Value":"\"nested\""},"Outputs":{"result":"step.Result"}}
               ]],"NextStepId":"Log"},
              {"Id":"Log","StepType":"WorkflowCli.Steps.Log, WorkflowCli",
               "Inputs":{"Message":"data[\"result\"]"}}]}
            """;
        var path = Path.Combine(Path.GetTempPath(), $"workflow-nested-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, WorkflowDiagram.Import(WorkflowDiagram.Export(workflow)));
            var result = await Run("run", path);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal("nested", (string?)JObject.Parse(result.Output)["result"]);
        }
        finally { File.Delete(path); }
    }

    /// <summary>Runs a workflow assembled from generated shapes to validate the authoring path end to end.</summary>
    [Fact]
    public async Task WorkflowCreatedFromLibraryShapesRuns()
    {
        var entries = JArray.Parse(XElement.Parse(DiagramLibrary.Generate()).Value);
        // Simulate configuring a generated palette shape without requiring an interactive draw.io session.
        XElement Shape(string type, string id, string inputs, string outputs)
        {
            var shape = entries.Select(entry => XDocument.Parse((string)entry["xml"]!)
                    .Descendants("object").Single())
                .Single(item => ((string?)item.Attribute("workflowType"))!.Contains($".{type},"));
            shape.SetAttributeValue("id", id);
            shape.SetAttributeValue("workflowInputs", inputs);
            shape.SetAttributeValue("workflowOutputs", outputs);
            return shape;
        }

        var diagram = XDocument.Parse(WorkflowDiagram.New("FromLibrary"));
        diagram.Descendants("root").Single().Add(
            Shape("Concat", "Greet", """{"Left":"\"Hello\"","Separator":"\", \"","Right":"data[\"name\"]"}""",
                """{"greeting":"step.Result"}"""),
            Shape("Log", "Print", """{"Message":"data[\"greeting\"]"}""", "{}"),
            Edge("link", "Greet", "Print"));
        var path = Path.Combine(Path.GetTempPath(), $"workflow-library-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, WorkflowDiagram.Import(diagram.ToString()));
            var data = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "examples", "hello-data.json"));
            var result = await Run("run", path, "--data", data);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal("Hello, BotNexus", (string?)JObject.Parse(result.Output)["greeting"]);
        }
        finally { File.Delete(path); }
    }

    /// <summary>Runs the CLI in a separate process to verify the same boundary used by real users.</summary>
    private static async Task<(int ExitCode, string Output, string Error)> Run(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        start.ArgumentList.Add(typeof(WorkflowData).Assembly.Location);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output, await error);
    }

    /// <summary>Creates a minimal marked draw.io shape for focused graph validation cases.</summary>
    private static XElement Step(string id, string type) =>
        new("object", new XAttribute("id", id), new XAttribute("label", type),
            new XAttribute("workflowKind", "step"),
            new XAttribute("workflowType", $"WorkflowCli.Steps.{type}, WorkflowCli"),
            new XAttribute("workflowProperties", "{}"), new XAttribute("workflowInputs", "{}"),
            new XElement("mxCell", new XAttribute("vertex", "1"), new XAttribute("parent", "1")));

    /// <summary>Creates an ordinary connector so tests can exercise inferred sequential links.</summary>
    private static XElement Edge(string id, string source, string target) =>
        new("mxCell", new XAttribute("id", id), new XAttribute("edge", "1"),
            new XAttribute("source", source), new XAttribute("target", target));
}
