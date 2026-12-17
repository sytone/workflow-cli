using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using WorkflowCli;

namespace WorkflowCli.Tests;

/// <summary>Verifies that exported skills work outside a checkout and refresh generated assets without discarding user edits.</summary>
public sealed class SkillBundleTests
{
    /// <summary>Exports through the same command available in the installed .NET tool.</summary>
    private static async Task<WorkflowCommandResult> Export(string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await WorkflowCommand.RunAsync(["skill", "export", directory], timeout.Token);
    }

    /// <summary>Locates canonical inputs only for synchronization assertions, not for the export operation.</summary>
    private static string SourceRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    /// <summary>Installs the same complete bundle as export and protects local edits on refresh.</summary>
    [Fact]
    public async Task InstallCopiesCompleteBundleAndPreservesEdits()
    {
        var root = Path.Combine(Path.GetTempPath(), $"workflow-skill-{Guid.NewGuid():N}");
        var installed = Path.Combine(root, "agent skills", "workflow-json");
        var exported = Path.Combine(root, "exported");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var result = await WorkflowCommand.RunAsync(["skill", "install", installed], timeout.Token);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Contains("Installed", result.Output);
            var export = await Export(exported);
            Assert.True(export.ExitCode == 0, export.Error);
            var files = Directory.GetFiles(exported, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(exported, path)).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(files, Directory.GetFiles(installed, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(installed, path)).Order(StringComparer.Ordinal).ToArray());
            foreach (var file in files)
                Assert.Equal(await File.ReadAllTextAsync(Path.Combine(exported, file)),
                    await File.ReadAllTextAsync(Path.Combine(installed, file)));

            var skill = Path.Combine(installed, "SKILL.md");
            await File.WriteAllTextAsync(skill, "local changes");
            var rejected = await WorkflowCommand.RunAsync(["skill", "install", installed], timeout.Token);
            Assert.NotEqual(0, rejected.ExitCode);
            Assert.Contains("Refusing to overwrite", rejected.Error);
            Assert.Equal("local changes", await File.ReadAllTextAsync(skill));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Requires an explicit destination and rejects extra installation arguments.</summary>
    [Theory]
    [InlineData("install")]
    [InlineData("install", "destination", "extra")]
    public async Task InstallRejectsInvalidArguments(params string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await WorkflowCommand.RunAsync(["skill", .. args], timeout.Token);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("skill <install|export> <directory>", result.Error);
    }

    /// <summary>Checks every local link stays in the copied skill and every bundled example matches its canonical source.</summary>
    [Fact]
    public async Task ExportedSkillIsSelfContainedAndIncludesCanonicalExamples()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-skill-{Guid.NewGuid():N}");
        try
        {
            var result = await Export(directory);
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal(
                await File.ReadAllTextAsync(Path.Combine(SourceRoot, ".github", "skills", "workflow-json", "SKILL.md")),
                await File.ReadAllTextAsync(Path.Combine(directory, "SKILL.md")));
            var onboarding = await File.ReadAllTextAsync(Path.Combine(directory, "references", "onboarding.md"));
            Assert.Contains("dotnet tool install", onboarding);
            Assert.Contains("skill export", onboarding);
            Assert.Contains("git clone", onboarding);
            var guide = await File.ReadAllTextAsync(Path.Combine(directory, "references", "guide.md"));
            Assert.Contains("## Writing definitions", guide);
            Assert.Contains("## Workflow persistence", guide);
            Assert.DoesNotContain("### Secret scanning", guide);
            Assert.DoesNotContain("CONTRIBUTING.md", guide);
            Assert.Contains("contribution guide in a source checkout", guide);

            var sourceExamples = Path.Combine(SourceRoot, "examples");
            var examples = Directory.GetFiles(sourceExamples, "*.json", SearchOption.AllDirectories);
            Assert.Equal(examples.Length,
                Directory.GetFiles(Path.Combine(directory, "assets", "examples"), "*.json", SearchOption.AllDirectories).Length);
            foreach (var example in examples)
            {
                var copied = Path.Combine(directory, "assets", "examples", Path.GetRelativePath(sourceExamples, example));
                Assert.Equal(await File.ReadAllTextAsync(example), await File.ReadAllTextAsync(copied));
            }
            foreach (var path in Directory.GetFiles(directory, "*.md", SearchOption.AllDirectories))
            {
                var content = await File.ReadAllTextAsync(path);
                foreach (Match link in Regex.Matches(content, @"\]\(([^)]+)\)"))
                {
                    var target = link.Groups[1].Value.Split('#', 2)[0];
                    if (target.Length == 0 || Uri.TryCreate(target, UriKind.Absolute, out _)) continue;
                    var fullPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, target.Replace('/', Path.DirectorySeparatorChar)));
                    Assert.True(fullPath.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                        $"Reference escapes the copied skill: {path} -> {target}");
                    Assert.True(File.Exists(fullPath) || Directory.Exists(fullPath), $"Missing bundled reference: {target}");
                }
            }
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies repeat exports preserve timestamps and only unmodified, previously owned JSON assets can be removed.</summary>
    [Fact]
    public async Task RefreshPreservesTimestampsAndCleansUpOwnedAssets()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-skill-{Guid.NewGuid():N}");
        try
        {
            var initial = await Export(directory);
            Assert.True(initial.ExitCode == 0, initial.Error);
            var skill = Path.Combine(directory, "SKILL.md");
            var original = await File.ReadAllTextAsync(skill);
            var lf = original.Replace("\r\n", "\n", StringComparison.Ordinal);
            var converted = original == lf ? lf.Replace("\n", "\r\n", StringComparison.Ordinal) : lf;
            await File.WriteAllTextAsync(skill, converted);
            var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
            var timestamp = DateTime.UtcNow.AddDays(-1);
            foreach (var path in files) File.SetLastWriteTimeUtc(path, timestamp);
            var times = files.ToDictionary(path => path, File.GetLastWriteTimeUtc);
            var repeated = await Export(directory);
            Assert.True(repeated.ExitCode == 0, repeated.Error);
            foreach (var (path, time) in times) Assert.Equal(time, File.GetLastWriteTimeUtc(path));
            Assert.Equal(converted, await File.ReadAllTextAsync(skill));

            var missing = Path.Combine(directory, "assets", "examples", "hello-data.json");
            File.Delete(missing);
            var manifestPath = Path.Combine(directory, ".workflow-cli-generated.json");
            var manifest = JObject.Parse(await File.ReadAllTextAsync(manifestPath));
            const string retired = "assets/examples/retired.json";
            var retiredPath = Path.Combine(directory, "assets", "examples", "retired.json");
            await File.WriteAllTextAsync(retiredPath, "{}");
            manifest[retired] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("{}")));
            await File.WriteAllTextAsync(manifestPath, manifest.ToString());
            var customPath = Path.Combine(directory, "assets", "examples", "custom.json");
            await File.WriteAllTextAsync(customPath, """{"Id":"Custom"}""");
            var repaired = await Export(directory);
            Assert.True(repaired.ExitCode == 0, repaired.Error);
            Assert.True(File.Exists(missing));
            Assert.False(File.Exists(retiredPath));
            Assert.Equal("""{"Id":"Custom"}""", await File.ReadAllTextAsync(customPath));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Rejects a tampered cleanup manifest before it can delete a file outside the selected export directory.</summary>
    [Fact]
    public async Task RejectsManifestTraversal()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-skill-{Guid.NewGuid():N}");
        var outsideName = $"workflow-skill-sentinel-{Guid.NewGuid():N}.json";
        var outside = Path.Combine(Path.GetTempPath(), outsideName);
        try
        {
            var initial = await Export(directory);
            Assert.True(initial.ExitCode == 0, initial.Error);
            await File.WriteAllTextAsync(outside, "{}");
            var manifestPath = Path.Combine(directory, ".workflow-cli-generated.json");
            var manifest = JObject.Parse(await File.ReadAllTextAsync(manifestPath));
            manifest["../" + outsideName] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("{}")));
            await File.WriteAllTextAsync(manifestPath, manifest.ToString());
            var rejected = await Export(directory);
            Assert.NotEqual(0, rejected.ExitCode);
            Assert.Contains("Invalid generated-file manifest path", rejected.Error);
            Assert.Equal("{}", await File.ReadAllTextAsync(outside));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            File.Delete(outside);
        }
    }

    /// <summary>Refreshes an older asset across checkout line-ending conversions, but still rejects substantive edits.</summary>
    [Theory]
    [InlineData("\r\n", "\n")]
    [InlineData("\n", "\r\n")]
    public async Task RefreshUpdatesOwnedAssetsButRejectsUserEdits(string manifestLineEnding, string checkoutLineEnding)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-skill-{Guid.NewGuid():N}");
        try
        {
            var initial = await Export(directory);
            Assert.True(initial.ExitCode == 0, initial.Error);
            const string relative = "assets/examples/hello.json";
            var example = Path.Combine(directory, "assets", "examples", "hello.json");
            var current = await File.ReadAllTextAsync(example);
            var manifestPath = Path.Combine(directory, ".workflow-cli-generated.json");
            var manifest = JObject.Parse(await File.ReadAllTextAsync(manifestPath));
            const string older = "{\n  \"Id\":\"OlderExample\"\n}\n";
            await File.WriteAllTextAsync(example, older.Replace("\n", checkoutLineEnding, StringComparison.Ordinal));
            manifest[relative] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                older.Replace("\n", manifestLineEnding, StringComparison.Ordinal))));
            await File.WriteAllTextAsync(manifestPath, manifest.ToString());
            var refreshed = await Export(directory);
            Assert.True(refreshed.ExitCode == 0, refreshed.Error);
            Assert.Equal(current, await File.ReadAllTextAsync(example));

            const string edited = """{"Id":"MyCustomWorkflow"}""";
            await File.WriteAllTextAsync(example, edited);
            var rejected = await Export(directory);
            Assert.NotEqual(0, rejected.ExitCode);
            Assert.Contains("Refusing to overwrite", rejected.Error);
            Assert.Equal(edited, await File.ReadAllTextAsync(example));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
