using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WorkflowCli.Tests;

/// <summary>Exercises uncertain network outcomes and competing clients against real durable engine state.</summary>
public sealed partial class ServerTests
{
    /// <summary>Rejects invalid submission data before any durable instance can be created.</summary>
    [Theory]
    [InlineData("""{"definitionId":"Storage","version":1,"data":[]}""")]
    [InlineData("""{"definitionId":"Storage","version":1,"reference":{}}""")]
    [InlineData("""{"definitionId":"Storage","version":0}""")]
    public async Task RejectsMalformedSubmissionsWithoutCreatingInstances(string json)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-invalid-{Guid.NewGuid():N}");
        try
        {
            await using var server = await Server.Start(directory);
            await Post(server.Client, "api/definitions", StorageDefinition());
            using var response = await server.Client.PostAsync("api/instances", new StringContent(json, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(0, (int)JObject.Parse(await server.Client.GetStringAsync("api/instances"))["total"]!);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Distinguishes an abandoned partial upload from a committed submission whose response the caller never received.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconcilesDisconnectedSubmissionByReference(bool completeRequest)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-disconnect-{Guid.NewGuid():N}");
        var reference = $"submission-{Guid.NewGuid():N}";
        try
        {
            string? id = null;
            await using (var server = await Server.Start(directory))
            {
                await Post(server.Client, "api/definitions", StorageDefinition());
                await Post(server.Client, "api/instances", new { definitionId = "Storage", version = 1, reference = "unrelated" });
                var address = new Uri(server.Client.BaseAddress!, "api/instances");
                using (var abandoned = new TcpClient())
                {
                    await abandoned.ConnectAsync(IPAddress.Loopback, address.Port);
                    var body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new { definitionId = "Storage", version = 1, reference }));
                    var headers = Encoding.ASCII.GetBytes($"POST {address.AbsolutePath} HTTP/1.1\r\nHost: {address.Authority}\r\nX-WorkflowCli: 1\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n");
                    await abandoned.GetStream().WriteAsync(headers);
                    await abandoned.GetStream().WriteAsync(body.AsMemory(0, completeRequest ? body.Length : body.Length / 2));
                    if (completeRequest)
                    {
                        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        JObject committed;
                        do
                        {
                            committed = JObject.Parse(await server.Client.GetStringAsync(
                                $"api/instances?reference={reference}", deadline.Token));
                            if ((int)committed["total"]! != 0) break;
                            await Task.Delay(100, deadline.Token);
                        } while (true);
                        Assert.Equal(1, (int)committed["total"]!);
                        id = (string)committed["items"]![0]!["id"]!;
                        // Deliberately never read the POST response: the caller cannot know whether it committed.
                    }
                    abandoned.Client.LingerState = new LingerOption(true, 0);
                }
                var reconciled = JObject.Parse(await server.Client.GetStringAsync($"api/instances?reference={reference}"));
                Assert.Equal(completeRequest ? 1 : 0, (int)reconciled["total"]!);
            }
            await using var recovered = await Server.Start(directory);
            var matches = JObject.Parse(await recovered.Client.GetStringAsync($"api/instances?reference={reference}"));
            Assert.Equal(completeRequest ? 1 : 0, (int)matches["total"]!);
            if (id is not null)
            {
                Assert.Equal(id, (string?)matches["items"]![0]!["id"]);
                var listed = await WorkflowCommand.RunAsync(["instance", "list", "--reference", reference, "--server", recovered.Client.BaseAddress!.ToString()], CancellationToken.None);
                Assert.True(listed.ExitCode == 0, listed.Error);
                Assert.Equal(id, (string?)JObject.Parse(listed.Output)["items"]![0]!["id"]);
                await WaitFor(recovered.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete");
            }
            Assert.Equal("ok", await SqliteScalar(directory, "PRAGMA integrity_check"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>Ensures a lost submission response produces one POST and an actionable correlation reference, never a hidden automatic replay.</summary>
    [Fact]
    public async Task AgentDoesNotReplayAnUnconfirmedSubmission()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-response-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var submissions = new List<JObject>();
        var transport = Task.Run(async () =>
        {
            while (true)
            {
                var context = await listener.GetContextAsync().WaitAsync(cancellation.Token);
                using var reader = new StreamReader(context.Request.InputStream);
                var body = JObject.Parse(await reader.ReadToEndAsync(cancellation.Token));
                if (context.Request.Url!.AbsolutePath.EndsWith("/definitions", StringComparison.Ordinal))
                {
                    var bytes = Encoding.UTF8.GetBytes("""{"id":"Storage","version":1}""");
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes, cancellation.Token);
                    context.Response.Close();
                }
                else
                {
                    submissions.Add(body);
                    context.Response.Abort();
                }
            }
        });
        WorkflowCommandResult result;
        try
        {
            var definition = Path.Combine(directory, "source.json");
            await File.WriteAllTextAsync(definition, StorageDefinition().ToString());
            result = await WorkflowCommand.RunAsync(["instance", "start", definition, "--server", $"http://127.0.0.1:{port}/test/"], cancellation.Token);
        }
        finally
        {
            cancellation.Cancel();
            listener.Close();
            try { await transport; }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (HttpListenerException) when (cancellation.IsCancellationRequested) { }
            Directory.Delete(directory, recursive: true);
        }
        Assert.NotEqual(0, result.ExitCode);
        var submission = Assert.Single(submissions);
        var reference = Assert.IsType<string>(submission.Value<string>("reference"));
        Assert.False(string.IsNullOrWhiteSpace(reference));
        Assert.Contains(reference, result.Error);
        Assert.Contains("unknown", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--reference", result.Error);
    }

    /// <summary>Checks interleaved clients, native workers, event delivery and lifecycle locks preserve each workflow's data through restart.</summary>
    [Fact]
    public async Task RecoversConcurrentSubmissionsEventsAndLifecycleChanges()
    {
        const int count = 16;
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-concurrent-{Guid.NewGuid():N}");
        try
        {
            string[] ids;
            var keys = Enumerable.Range(0, count).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
            await using (var server = await Server.Start(directory))
            {
                var definition = JObject.Parse("""
                    {"Id":"Concurrent","Version":1,"Steps":[{"Id":"Wait","StepType":"WorkflowCore.Primitives.WaitFor, WorkflowCore",
                    "Inputs":{"EventName":"\"signal\"","EventKey":"data[\"key\"]"},"Outputs":{"received":"step.EventData"}}]}
                    """);
                await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Post(server.Client, "api/definitions", definition)));
                var starts = await Task.WhenAll(keys.Select(key => Post(server.Client, "api/instances",
                    new { definitionId = "Concurrent", version = 1, reference = key, data = new { key } })));
                ids = starts.Select(start => (string)start["id"]!).ToArray();
                Assert.Equal(count, ids.Distinct(StringComparer.Ordinal).Count());
                await Task.WhenAll(ids.Select(id => WaitFor(server.Client, id, snapshot => snapshot["subscriptions"]!.Any())));
                await Task.WhenAll(ids.Take(count / 2).Select(id => Control(server.Client, id, "suspend")));
                await Task.WhenAll(
                    keys.Select(key => Post(server.Client, "api/events", new { name = "signal", key, data = $"approved:{key}" }))
                    .Concat(Enumerable.Range(0, 4).Select(_ => Post(server.Client, "api/definitions", definition))));
            }
            await using var recovered = await Server.Start(directory);
            await Task.WhenAll(ids.Take(count / 2).Select(id => Control(recovered.Client, id, "resume")));
            var completed = await Task.WhenAll(ids.Select(id => WaitFor(recovered.Client, id, snapshot => (string?)snapshot["instance"]!["status"] == "Complete")));
            for (var index = 0; index < count; index++)
            {
                Assert.Equal(keys[index], (string?)completed[index]["instance"]!["data"]!["key"]);
                Assert.Equal($"approved:{keys[index]}", (string?)completed[index]["instance"]!["data"]!["received"]);
            }
            Assert.Equal(count, (int)JObject.Parse(await recovered.Client.GetStringAsync("api/instances"))["total"]!);
            Assert.Single(JArray.Parse(await recovered.Client.GetStringAsync("api/definitions")));
            Assert.Equal("ok", await SqliteScalar(directory, "PRAGMA integrity_check"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
}
