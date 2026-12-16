using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using WorkflowCli;

namespace WorkflowCli.Tests;

/// <summary>Checks that agent references stay aligned with the executable catalog without damaging hand-written guidance.</summary>
public sealed class StepReferenceTests
{
    /// <summary>Generates references through the real CLI with a bounded lifetime and captured diagnostics.</summary>
    private static async Task<WorkflowCommandResult> Generate(string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await WorkflowCommand.RunAsync(["steps", "--references", directory], timeout.Token);
    }

    /// <summary>Ensures every reflected step has a linked page with accurate bindings and a compilable JSON example.</summary>
    [Fact]
    public async Task ReferencesCoverCatalogWithLoadableExamples()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-references-{Guid.NewGuid():N}");
        try
        {
            var result = await Generate(directory);
            Assert.True(result.ExitCode == 0, result.Error);
            var index = await File.ReadAllTextAsync(Path.Combine(directory, "index.md"));
            var files = Regex.Matches(index, @"\]\((step-[^)]+\.md)\)")
                .Select(match => match.Groups[1].Value).ToArray();
            var shapes = JArray.Parse(XElement.Parse(DiagramLibrary.Generate()).Value)
                .Select(entry => XDocument.Parse((string)entry["xml"]!).Descendants("object").Single()).ToArray();
            Assert.Equal(shapes.Length, files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(shapes.Length + 1, Directory.GetFiles(directory, "*.md").Length);

            var pages = new List<string>();
            foreach (var file in files)
                pages.Add(await File.ReadAllTextAsync(Path.Combine(directory, file)));
            foreach (var shape in shapes)
            {
                var type = (string)shape.Attribute("workflowType")!;
                Assert.Contains(type, index);
                var page = Assert.Single(pages, page => page.Contains($"StepType: `{type}`", StringComparison.Ordinal));
                Assert.Contains((string)shape.Attribute("workflowDescription")!, page);
                foreach (var attribute in new[] { "workflowInputMetadata", "workflowOutputMetadata" })
                    foreach (var property in JObject.Parse((string)shape.Attribute(attribute)!).Properties())
                    {
                        Assert.Contains($"`{property.Name}`", page);
                        Assert.Contains(property.Value.Value<string>()!, page);
                    }

                var example = Regex.Match(page, @"```json\n(?<json>.*?)\n```", RegexOptions.Singleline);
                Assert.True(example.Success, $"Missing JSON example for {type}.");
                var step = JObject.Parse(example.Groups["json"].Value);
                Assert.Equal(type, step["StepType"]?.Value<string>());
                var definition = new JObject
                {
                    ["Id"] = "ReferenceExample", ["Version"] = 1, ["Steps"] = new JArray(step)
                };
                var path = Path.Combine(directory, "example.json");
                await File.WriteAllTextAsync(path, definition.ToString());
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var validated = await WorkflowCommand.RunAsync(["validate", path], timeout.Token);
                Assert.True(validated.ExitCode == 0, $"{type}: {validated.Error}");
            }
            Assert.Contains("System.Int32", Assert.Single(pages, page => page.Contains("StepType: `WorkflowCli.Steps.HttpRequest,")));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Executes the nested JSON-string examples to catch escaping mistakes that definition compilation alone cannot detect.</summary>
    [Theory]
    [InlineData("jsonextract", "status", "ready")]
    [InlineData("runpowershell", "greeting", "Hello, BotNexus")]
    public async Task GeneratedExamplesPreserveNestedJsonValues(string stepName, string output, string expected)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-references-{Guid.NewGuid():N}");
        try
        {
            var generated = await Generate(directory);
            Assert.True(generated.ExitCode == 0, generated.Error);
            var page = await File.ReadAllTextAsync(Path.Combine(directory, $"step-workflowcli-steps-{stepName}.md"));
            var example = Regex.Match(page, @"```json\n(?<json>.*?)\n```", RegexOptions.Singleline);
            var definition = new JObject
            {
                ["Id"] = "NestedJsonReference", ["Version"] = 1,
                ["Steps"] = new JArray(JObject.Parse(example.Groups["json"].Value))
            };
            var path = Path.Combine(directory, "example.json");
            await File.WriteAllTextAsync(path, definition.ToString());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var result = await WorkflowCommand.RunAsync(["run", path, "--timeout", "15", "--allow-process"], timeout.Token);
            Assert.True(result.ExitCode == 0, result.Error);
            using var data = JsonDocument.Parse(result.Output);
            Assert.Equal(expected, data.RootElement.GetProperty(output).GetString()!.Trim());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies repeat builds avoid timestamp churn, restore missing pages, and remove only obsolete generated files.</summary>
    [Fact]
    public async Task RegenerationPreservesUnchangedAndHandWrittenFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-references-{Guid.NewGuid():N}");
        try
        {
            var initial = await Generate(directory);
            Assert.True(initial.ExitCode == 0, initial.Error);
            var files = Directory.GetFiles(directory, "*.md");
            var timestamp = DateTime.UtcNow.AddDays(-1);
            foreach (var path in files) File.SetLastWriteTimeUtc(path, timestamp);
            var times = files.ToDictionary(path => path, File.GetLastWriteTimeUtc);
            var obsolete = Path.Combine(directory, "step-obsolete.md");
            File.Copy(files.First(path => Path.GetFileName(path) != "index.md"), obsolete);
            var handWritten = Path.Combine(directory, "step-handwritten.md");
            await File.WriteAllTextAsync(handWritten, "Keep this manually maintained guidance.");

            var repeated = await Generate(directory);
            Assert.True(repeated.ExitCode == 0, repeated.Error);
            Assert.False(File.Exists(obsolete));
            Assert.Equal("Keep this manually maintained guidance.", await File.ReadAllTextAsync(handWritten));
            foreach (var (path, time) in times) Assert.Equal(time, File.GetLastWriteTimeUtc(path));

            var missing = files.First(path => Path.GetFileName(path) != "index.md");
            File.Delete(missing);
            var repaired = await Generate(directory);
            Assert.True(repaired.ExitCode == 0, repaired.Error);
            Assert.True(File.Exists(missing));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Refuses to overwrite a hand-written index or step page when its name collides with generated output.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsHandWrittenOutputCollisions(bool index)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-references-{Guid.NewGuid():N}");
        try
        {
            var initial = await Generate(directory);
            Assert.True(initial.ExitCode == 0, initial.Error);
            var path = index ? Path.Combine(directory, "index.md")
                : Directory.GetFiles(directory, "step-*.md").First();
            await File.WriteAllTextAsync(path, "Hand-written content.");
            var result = await Generate(directory);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Refusing to overwrite", result.Error);
            Assert.Equal("Hand-written content.", await File.ReadAllTextAsync(path));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
