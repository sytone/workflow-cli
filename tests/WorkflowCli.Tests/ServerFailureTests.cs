using System.Diagnostics;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WorkflowCli.Tests;

/// <summary>Exercises destructive faults only against test-owned processes and disposable state directories.</summary>
public sealed partial class ServerTests
{
    /// <summary>Preserves failure history and reaps grandchildren when the executable itself is killed but the server survives.</summary>
    [WindowsTheory]
    [InlineData("RunPowerShell")]
    [InlineData("RunProcess")]
    public async Task RetriesKilledChildWithoutLeavingOrphans(string stepType)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-child-{Guid.NewGuid():N}");
        Process[] descendants = [];
        try
        {
            await using var server = await Server.Start(directory, allowProcess: true);
            await Post(server.Client, "api/definitions", ActiveProcessDefinition(directory, stepType));
            var id = (string)(await Post(server.Client, "api/instances",
                new { definitionId = "ActiveProcess", version = 1, data = new { path = Path.Combine(directory, "before.txt") } }))["id"]!;
            descendants = await ActiveDescendants(directory);
            descendants[0].Kill(entireProcessTree: false);
            var failed = await WaitFor(server.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Suspended" && snapshot["errors"]!.Any());
            Assert.Contains("exited with code", failed["errors"]!.ToString());
            await Until(() => descendants.All(process => process.HasExited), "A failed tool left a running grandchild.");
            await File.WriteAllTextAsync(Path.Combine(directory, "release"), "");
            await Control(server.Client, id, "retry");
            var complete = await WaitFor(server.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal("recovered", ((string?)complete["instance"]!["data"]!["result"])?.Trim());
            Assert.Equal("once", await File.ReadAllTextAsync(Path.Combine(directory, "before.txt")));
        }
        finally
        {
            await StopDescendants(descendants);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Sends a genuine Ctrl+C only to a private console and proves shutdown cancels tools and preserves recoverable state.</summary>
    [WindowsTheory]
    [InlineData("RunPowerShell")]
    [InlineData("RunProcess")]
    public async Task GracefullyStopsActiveProcessOnCtrlC(string stepType)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-console-{Guid.NewGuid():N}");
        Process[] descendants = [];
        try
        {
            string id;
            await using (var first = await Server.Start(directory, allowProcess: true, isolatedConsole: true))
            {
                var definition = ActiveProcessDefinition(directory, stepType);
                definition["DefaultErrorBehavior"] = "Retry";
                definition["DefaultErrorRetryInterval"] = "00:00:01";
                await Post(first.Client, "api/definitions", definition);
                id = (string)(await Post(first.Client, "api/instances",
                    new { definitionId = "ActiveProcess", version = 1, data = new { path = Path.Combine(directory, "before.txt") } }))["id"]!;
                descendants = await ActiveDescendants(directory);
                await first.Process.StandardInput.WriteLineAsync("stop");
                await first.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
                Assert.True(first.Process.ExitCode == 0, await first.Errors);
                await Until(() => descendants.All(process => process.HasExited), "Ctrl+C left active script descendants.");
            }
            await File.WriteAllTextAsync(Path.Combine(directory, "release"), "");
            await using var recovered = await Server.Start(directory, allowProcess: true);
            await WaitFor(recovered.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal("once", await File.ReadAllTextAsync(Path.Combine(directory, "before.txt")));
        }
        finally
        {
            await StopDescendants(descendants);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Contains background grandchildren even when a successful tool deliberately leaves them running.</summary>
    [WindowsTheory]
    [InlineData("RunPowerShell")]
    [InlineData("RunProcess")]
    public async Task ReapsBackgroundChildrenAfterSuccessfulStep(string stepType)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-background-{Guid.NewGuid():N}");
        Process[] descendants = [];
        try
        {
            await using var server = await Server.Start(directory, allowProcess: true);
            await Post(server.Client, "api/definitions", ActiveProcessDefinition(directory, stepType, cleanupChild: false));
            var id = (string)(await Post(server.Client, "api/instances",
                new { definitionId = "ActiveProcess", version = 1, data = new { path = Path.Combine(directory, "before.txt") } }))["id"]!;
            descendants = await ActiveDescendants(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "release"), "");
            await WaitFor(server.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            await Until(() => descendants.All(process => process.HasExited), "A successful process step left a background child.");
        }
        finally
        {
            await StopDescendants(descendants);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Proves a process deadline reaps the entire active tree and leaves a visible retryable failure.</summary>
    [WindowsTheory]
    [InlineData("RunPowerShell")]
    [InlineData("RunProcess")]
    public async Task TimesOutActiveProcessTree(string stepType)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-deadline-{Guid.NewGuid():N}");
        Process[] descendants = [];
        try
        {
            await using var server = await Server.Start(directory, allowProcess: true);
            var definition = ActiveProcessDefinition(directory, stepType);
            definition["Steps"]![1]!["Inputs"]!["TimeoutSeconds"] = "8";
            await Post(server.Client, "api/definitions", definition);
            var id = (string)(await Post(server.Client, "api/instances",
                new { definitionId = "ActiveProcess", version = 1, data = new { path = Path.Combine(directory, "before.txt") } }))["id"]!;
            descendants = await ActiveDescendants(directory);
            var failed = await WaitFor(server.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Suspended" && snapshot["errors"]!.Any());
            Assert.Contains("cancelled or timed out", failed["errors"]!.ToString());
            await Until(() => descendants.All(process => process.HasExited), "A process timeout left an active descendant.");
        }
        finally
        {
            await StopDescendants(descendants);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Proves both process runners contain descendants on abrupt host loss and recover the original instance.</summary>
    [WindowsTheory]
    [InlineData("RunPowerShell", false)]
    [InlineData("RunProcess", false)]
    [InlineData("RunPowerShell", true)]
    public async Task RecoversActiveProcessAfterHostCrash(string stepType, bool killEntireTree)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-crash-{Guid.NewGuid():N}");
        Process[] descendants = [];
        try
        {
            string id;
            await using (var first = await Server.Start(directory, allowProcess: true))
            {
                await Post(first.Client, "api/definitions", ActiveProcessDefinition(directory, stepType));
                id = (string)(await Post(first.Client, "api/instances",
                    new { definitionId = "ActiveProcess", version = 1, data = new { path = Path.Combine(directory, "before.txt") } }))["id"]!;
                descendants = await ActiveDescendants(directory);
                first.Process.Kill(entireProcessTree: killEntireTree);
                await first.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                await Until(() => descendants.All(process => process.HasExited), "Descendants survived their workflow host.");
            }

            await File.WriteAllTextAsync(Path.Combine(directory, "release"), "");
            await using var recovered = await Server.Start(directory, allowProcess: true);
            var complete = await WaitFor(recovered.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal("recovered", ((string?)complete["instance"]!["data"]!["result"])?.Trim());
            Assert.Equal("once", await File.ReadAllTextAsync(Path.Combine(directory, "before.txt")));
            var instances = JObject.Parse(await recovered.Client.GetStringAsync("api/instances"));
            Assert.Equal(1, (int)instances["total"]!);
        }
        finally
        {
            await StopDescendants(descendants);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Creates a blocked script with a grandchild, an observable readiness marker and an idempotent release gate.</summary>
    private static JObject ActiveProcessDefinition(string directory, string stepType, bool cleanupChild = true)
    {
        var childScript = Convert.ToBase64String(Encoding.Unicode.GetBytes("Start-Sleep -Seconds 90"));
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $directory = '{{directory.Replace("'", "''")}}'
            $child = Start-Process -FilePath (Get-Process -Id $PID).Path -NoNewWindow -PassThru -ArgumentList @('-NoLogo', '-NoProfile', '-NonInteractive', '-EncodedCommand', '{{childScript}}')
            try {
                $marker = Join-Path $directory 'active.json'
                [IO.File]::WriteAllText("$marker.tmp", (@{ parent = $PID; child = $child.Id } | ConvertTo-Json -Compress))
                [IO.File]::Move("$marker.tmp", $marker, $true)
                while (-not (Test-Path (Join-Path $directory 'release'))) { Start-Sleep -Milliseconds 50 }
                Write-Output 'recovered'
            } finally {
                if ({{(cleanupChild ? "$true" : "$false")}} -and -not $child.HasExited) { $child.Kill($true); $child.WaitForExit() }
            }
            """;
        var inputs = stepType == "RunPowerShell"
            ? new JObject { ["Script"] = JsonConvert.SerializeObject(script) }
            : new JObject
            {
                ["FileName"] = "\"pwsh\"",
                ["Arguments"] = JsonConvert.SerializeObject("-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
            };
        inputs["TimeoutSeconds"] = "60";
        return new JObject
        {
            ["Id"] = "ActiveProcess", ["Version"] = 1, ["DefaultErrorBehavior"] = "Suspend",
            ["Steps"] = new JArray
            {
                JObject.Parse("""
                    {"Id":"Before","StepType":"WorkflowCli.Steps.WriteFile, WorkflowCli",
                     "Inputs":{"Path":"data[\"path\"]","Content":"\"once\"","Append":"true"},"NextStepId":"Run"}
                    """),
                new JObject
                {
                    ["Id"] = "Run", ["StepType"] = $"WorkflowCli.Steps.{stepType}, WorkflowCli",
                    ["Inputs"] = inputs, ["Outputs"] = new JObject { ["result"] = "step.StandardOutput" }
                }
            }
        };
    }

    /// <summary>Captures handles to the exact script processes after their atomic readiness marker is visible.</summary>
    private static async Task<Process[]> ActiveDescendants(string directory)
    {
        var identities = await ReadReadinessMarker(Path.Combine(directory, "active.json"));
        var processes = new[] { "parent", "child" }.Select(name => Process.GetProcessById((int)identities[name]!)).ToArray();
        foreach (var process in processes)
        {
            _ = process.SafeHandle;
            Assert.False(process.HasExited);
        }
        return processes;
    }

    /// <summary>Waits for an atomic marker rename to become readable, not just visible, on Windows.</summary>
    private static async Task<JObject> ReadReadinessMarker(string marker)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        JObject? identities = null;
        await Until(() =>
        {
            try
            {
                identities = JObject.Parse(File.ReadAllText(marker));
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (IOException error) when (error.HResult == sharingViolation) { return false; }
        }, "The active script did not publish a readable readiness marker.");
        return identities!;
    }

    /// <summary>Distinguishes an unreadable marker from a completed readiness signal without hiding malformed JSON.</summary>
    [WindowsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitsForReadableProcessMarker(bool validJson)
    {
        var directory = Directory.CreateTempSubdirectory("workflow-readiness-");
        try
        {
            var marker = Path.Combine(directory.FullName, "active.json");
            await File.WriteAllTextAsync(marker, validJson ? """{"parent":1,"child":2}""" : "invalid JSON");
            Task<JObject> read;
            using (File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                read = ReadReadinessMarker(marker);
                Assert.False(read.IsCompleted);
            }
            if (validJson)
                Assert.Equal(2, (int)(await read)["child"]!);
            else
                await Assert.ThrowsAsync<JsonReaderException>(() => read);
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>Bounds polling without fixed scheduling delays and captures optional diagnostics on timeout.</summary>
    private static async Task Until(Func<bool> predicate, string failure, Func<string>? diagnostics = null)
    {
        var deadline = Stopwatch.StartNew();
        while (!predicate())
        {
            if (deadline.Elapsed >= TimeSpan.FromSeconds(10))
                Assert.Fail(diagnostics is null ? failure : $"{failure}{Environment.NewLine}{diagnostics()}");
            await Task.Delay(50);
        }
    }

    /// <summary>Reaps only captured test-owned processes, including when a containment assertion fails.</summary>
    private static async Task StopDescendants(IEnumerable<Process> processes)
    {
        foreach (var process in processes)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally { process.Dispose(); }
        }
    }
}

/// <summary>Reports Windows-only process containment cases as skipped on other operating systems.</summary>
internal sealed class WindowsTheoryAttribute : TheoryAttribute
{
    /// <summary>Requires the actual Windows job-object and console APIs rather than passing an unexecuted test.</summary>
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Requires Windows process and console lifetime semantics.";
    }
}
