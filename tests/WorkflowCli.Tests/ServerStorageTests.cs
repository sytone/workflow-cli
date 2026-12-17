using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;

namespace WorkflowCli.Tests;

/// <summary>Verifies explicit storage failures and recovery without altering shared disks, permissions or services.</summary>
public sealed partial class ServerTests
{
    /// <summary>Recovers an event whose delivery hit real SQLITE_FULL while persisting workflow state, not just during HTTP submission.</summary>
    [Fact]
    public async Task RecoversInFlightEventAfterSqliteFull()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-delivery-full-{Guid.NewGuid():N}");
        var limit = Path.Combine(directory, "page-limit.txt");
        var payload = new string('x', 1024 * 1024);
        try
        {
            string id;
            await using (var server = await Server.Start(directory, environment: new Dictionary<string, string>
            {
                ["DOTNET_STARTUP_HOOKS"] = typeof(StartupHook).Assembly.Location,
                [StartupHook.PageLimitVariable] = limit
            }))
            {
                await Post(server.Client, "api/definitions", JObject.Parse("""
                    {"Id":"StorageEvent","Version":1,"Steps":[{"Id":"Wait","StepType":"WorkflowCore.Primitives.WaitFor, WorkflowCore",
                    "Inputs":{"EventName":"\"large\"","EventKey":"\"storage\""},"Outputs":{"payload":"step.EventData"}}]}
                    """));
                id = (string)(await Post(server.Client, "api/instances", new { definitionId = "StorageEvent", version = 1 }))["id"]!;
                await WaitFor(server.Client, id, snapshot => snapshot["subscriptions"]!.Any());
                await Post(server.Client, "api/events", new { name = "large", key = "storage", data = payload, effectiveDate = DateTime.UtcNow.AddSeconds(3) });
                var pages = Convert.ToInt32(await SqliteScalar(directory, "PRAGMA page_count"));
                await SetPageLimit(limit, pages + 8);
                await Until(() => server.Diagnostics.Contains("SQLite Error 13", StringComparison.Ordinal), "Workflow persistence did not encounter the intended SQLITE_FULL fault.");
            }
            File.Delete(limit);
            await using var recovered = await Server.Start(directory);
            var complete = await WaitFor(recovered.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal(payload, (string?)complete["instance"]!["data"]!["payload"]);
            Assert.Equal("ok", await SqliteScalar(directory, "PRAGMA integrity_check"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Forces actual SQLITE_FULL on every server connection and checks failed operations leave no partial registrations or instances.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecoversFromSqliteFullWithoutPartialSubmission(bool failDefinition)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-full-{Guid.NewGuid():N}");
        var limit = Path.Combine(directory, "page-limit.txt");
        try
        {
            await using (var server = await Server.Start(directory, environment: new Dictionary<string, string>
            {
                ["DOTNET_STARTUP_HOOKS"] = typeof(StartupHook).Assembly.Location,
                [StartupHook.PageLimitVariable] = limit
            }))
            {
                var definition = StorageDefinition();
                if (!failDefinition) await Post(server.Client, "api/definitions", definition);
                var pages = Convert.ToInt32(await SqliteScalar(directory, "PRAGMA page_count"));
                await SetPageLimit(limit, pages + 8);
                var payload = new string('x', 1024 * 1024);
                if (failDefinition) definition["Description"] = payload;
                var body = failDefinition ? definition : JObject.FromObject(new { definitionId = "Storage", version = 1, data = new { payload } });
                using var failed = await server.Client.PostAsync(failDefinition ? "api/definitions" : "api/instances",
                    new StringContent(body.ToString(), Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
                File.Delete(limit);
                await Until(() => server.Diagnostics.Contains("SQLite Error 13:", StringComparison.Ordinal),
                    "The failed management request did not report SQLITE_FULL.", () => server.Diagnostics);
                var listed = JObject.Parse(await server.Client.GetStringAsync("api/instances"));
                Assert.Equal(0, (int)listed["total"]!);
                if (failDefinition)
                {
                    Assert.Empty(JArray.Parse(await server.Client.GetStringAsync("api/definitions")));
                    Assert.Equal(0L, await SqliteScalar(directory, "SELECT COUNT(*) FROM CliDefinitions"));
                    definition.Remove("Description");
                    await Post(server.Client, "api/definitions", definition);
                }
                var started = await Post(server.Client, "api/instances", new { definitionId = "Storage", version = 1, data = new { payload } });
                await WaitFor(server.Client, (string)started["id"]!, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            }
            await using var recovered = await Server.Start(directory);
            Assert.Equal(1, (int)JObject.Parse(await recovered.Client.GetStringAsync("api/instances"))["total"]!);
            Assert.Equal("ok", await SqliteScalar(directory, "PRAGMA integrity_check"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Rejects corrupt, read-only or exclusively locked databases without replacing saved state, then recovers after repair.</summary>
    [WindowsTheory]
    [InlineData("corrupt")]
    [InlineData("read-only")]
    [InlineData("exclusive-lock")]
    public async Task RejectsUnavailableStorageAndRecovers(string fault)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-storage-{Guid.NewGuid():N}");
        var database = Path.Combine(directory, "workflow.db");
        try
        {
            await using (var seed = await Server.Start(directory))
                await Post(seed.Client, "api/definitions", StorageDefinition());
            var saved = await File.ReadAllBytesAsync(database);
            FileStream? held = null;
            try
            {
                if (fault == "corrupt") await File.WriteAllTextAsync(database, "This disposable fixture is not a SQLite database.");
                if (fault == "read-only")
                {
                    File.SetAttributes(database, File.GetAttributes(database) | FileAttributes.ReadOnly);
                    var error = await Assert.ThrowsAsync<SqliteException>(() => SqliteScalar(directory, "UPDATE CliDefinitions SET Json=Json"));
                    Assert.Equal(8, error.SqliteErrorCode);
                }
                if (fault == "exclusive-lock") held = new FileStream(database, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var failed = await WorkflowCommand.RunAsync(["server", "--state-dir", directory, "--no-browser"], deadline.Token);
                Assert.NotEqual(0, failed.ExitCode);
                Assert.Contains("Error:", failed.Error);
                Assert.DoesNotContain("Server:", failed.Output);
                if (fault == "corrupt") Assert.StartsWith("This disposable fixture", await File.ReadAllTextAsync(database));
            }
            finally
            {
                held?.Dispose();
                File.SetAttributes(database, FileAttributes.Normal);
            }
            if (fault == "corrupt") await File.WriteAllBytesAsync(database, saved);
            else Assert.Equal(saved, await File.ReadAllBytesAsync(database));
            await using var recovered = await Server.Start(directory);
            Assert.Single(JArray.Parse(await recovered.Client.GetStringAsync("api/definitions")));
            var started = await Post(recovered.Client, "api/instances", new { definitionId = "Storage", version = 1 });
            await WaitFor(recovered.Client, (string)started["id"]!, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            Assert.Equal("ok", await SqliteScalar(directory, "PRAGMA integrity_check"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Crashes a writer after dirty pages spill to disk, then verifies SQLite hot-journal rollback preserves the saved definition.</summary>
    [Fact]
    public async Task RollsBackUncommittedPagesAfterWriterCrash()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-transaction-{Guid.NewGuid():N}");
        var database = Path.Combine(directory, "workflow.db");
        try
        {
            await using (var seed = await Server.Start(directory))
                await Post(seed.Client, "api/definitions", StorageDefinition());
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            start.ArgumentList.Add(typeof(Cli).Assembly.Location);
            start.ArgumentList.Add("--help");
            start.Environment["DOTNET_STARTUP_HOOKS"] = typeof(StartupHook).Assembly.Location;
            start.Environment[StartupHook.TransactionVariable] = database;
            using (var writer = Process.Start(start)!)
            {
                var errors = writer.StandardError.ReadToEndAsync();
                try
                {
                    await Until(() => File.Exists(database + ".transaction-ready") || writer.HasExited, "The transaction writer did not become ready.");
                    Assert.False(writer.HasExited, writer.HasExited ? await errors : "");
                    Assert.True(new FileInfo(database + "-journal").Length > 512, "The transaction did not create an on-disk rollback journal.");
                    writer.Kill(entireProcessTree: false);
                    await writer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                finally
                {
                    if (!writer.HasExited) { writer.Kill(entireProcessTree: true); await writer.WaitForExitAsync(); }
                }
            }
            await using var recovered = await Server.Start(directory);
            Assert.Single(JArray.Parse(await recovered.Client.GetStringAsync("api/definitions")));
            Assert.Equal("ok", await SqliteScalar(directory, "PRAGMA integrity_check"));
            var started = await Post(recovered.Client, "api/instances", new { definitionId = "Storage", version = 1 });
            await WaitFor(recovered.Client, (string)started["id"]!, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Releases a genuine competing writer and proves the blocked API operation commits exactly one valid definition.</summary>
    [Fact]
    public async Task RecoversAfterSqliteWriterContention()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-lock-{Guid.NewGuid():N}");
        try
        {
            await using var server = await Server.Start(directory);
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory, "workflow.db"), Pooling = false
            }.ToString());
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            var submission = Post(server.Client, "api/definitions", StorageDefinition());
            await Task.Delay(300);
            Assert.False(submission.IsCompleted);
            transaction.Commit();
            await submission.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Single(JArray.Parse(await server.Client.GetStringAsync("api/definitions")));
            Assert.Equal("ok", await SqliteScalar(directory, "PRAGMA integrity_check"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Provides one small executable definition so every storage recovery proves the saved engine state remains usable.</summary>
    private static JObject StorageDefinition() => JObject.Parse("""
        {"Id":"Storage","Version":1,"Steps":[{"Id":"Done","StepType":"WorkflowCli.Steps.SetText, WorkflowCli",
        "Inputs":{"Value":"\"intact\""},"Outputs":{"result":"step.Result"}}]}
        """);

    /// <summary>Publishes a complete quota atomically so concurrent SQLite opens never read a half-written test configuration.</summary>
    private static async Task SetPageLimit(string path, int pages)
    {
        await File.WriteAllTextAsync(path + ".pending", pages.ToString(System.Globalization.CultureInfo.InvariantCulture));
        File.Move(path + ".pending", path, overwrite: true);
    }

    /// <summary>Reads native SQLite diagnostics through a non-pooled connection to the disposable test database.</summary>
    private static async Task<object?> SqliteScalar(string directory, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "workflow.db"), Pooling = false
        }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
