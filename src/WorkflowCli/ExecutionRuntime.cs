using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WorkflowCli.Commands;
using WorkflowCore.Interface;
using WorkflowCore.Models;
using WorkflowCore.Persistence.EntityFramework.Models;
using WorkflowCore.Persistence.Sqlite;

namespace WorkflowCli;

/// <summary>Owns a single durable engine and its immutable definition registry for one local state directory.</summary>
internal sealed class ExecutionRuntime : IDisposable
{
    private readonly FileStream ownership;
    private readonly ServiceProvider provider;
    private readonly string connectionString;
    private readonly Dictionary<(string Id, int Version), JObject> definitions = [];
    private bool started;

    /// <summary>Gets the native controller used for lifecycle operations rather than editing engine records directly.</summary>
    internal IWorkflowHost Host { get; }
    /// <summary>Gets the explicit server-wide permission for process and PowerShell steps.</summary>
    internal bool AllowProcess { get; }

    /// <summary>Acquires exclusive ownership before opening storage and reloads all definitions before execution starts.</summary>
    internal ExecutionRuntime(string directory, bool allowProcess, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        try { ownership = new FileStream(Path.Combine(directory, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("A server is already using this state directory, or its ownership file cannot be locked.", error); }
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "workflow.db"),
            Pooling = false,
            DefaultTimeout = 30
        }.ToString();
        AllowProcess = allowProcess;
        try
        {
            provider = WorkflowDefinitionLoader.CreateProvider(allowProcess, cancellationToken, connectionString);
            Host = provider.GetRequiredService<IWorkflowHost>();
            Host.PersistenceStore.EnsureStoreExists();
            using var connection = OpenConnection();
            if (SQLitePCL.raw.sqlite3_db_readonly(connection.Handle, "main") != 0)
                throw new IOException("The state database is read-only. Restore write access before starting the server.");
            using var schema = connection.CreateCommand();
            schema.CommandText = "CREATE TABLE IF NOT EXISTS CliDefinitions (Id TEXT NOT NULL, Version INTEGER NOT NULL, Json TEXT NOT NULL, PRIMARY KEY (Id, Version))";
            schema.ExecuteNonQuery();
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT Json FROM CliDefinitions ORDER BY Id, Version";
            using var rows = query.ExecuteReader();
            while (rows.Read())
            {
                var source = JObject.Parse(rows.GetString(0));
                var definition = WorkflowDefinitionLoader.Load(provider, source);
                definitions.Add((definition.Id, definition.Version), source);
            }
            Host.OnStepError += (workflow, step, error) =>
                Console.Error.WriteLine($"Instance '{workflow.Id}', step '{step.ExternalId}' failed: {error.Message}");
            Host.Start();
            started = true;
        }
        catch
        {
            provider?.Dispose();
            ownership.Dispose();
            throw;
        }
    }

    /// <summary>Opens a non-pooled connection so shutdown releases database handles deterministically.</summary>
    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Returns saved source definitions so clients can inspect effective retry configuration.</summary>
    internal object Definitions() => definitions.OrderBy(item => item.Key.Id, StringComparer.Ordinal).ThenBy(item => item.Key.Version)
        .Select(item => new { id = item.Key.Id, version = item.Key.Version, definition = item.Value.DeepClone() }).ToArray();

    /// <summary>Rejects changed versions and commits source before allowing an instance to reference it.</summary>
    internal object Register(JObject source)
    {
        source = (JObject)source.DeepClone();
        WorkflowDefinitionLoader.ApplyDefaults(source, "Retry");
        var id = RequiredText(source, "Id");
        var version = RequiredVersion(source, "Version");
        if (definitions.TryGetValue((id, version), out var existing))
        {
            if (!JToken.DeepEquals(existing, source))
                throw new InvalidOperationException("This definition version already exists with different content. Increment Version.");
            return new { id, version };
        }
        var definition = WorkflowDefinitionLoader.Load(provider, source);
        try
        {
            using var connection = OpenConnection();
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO CliDefinitions (Id, Version, Json) VALUES ($id, $version, $json)";
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$version", version);
            insert.Parameters.AddWithValue("$json", source.ToString(Formatting.None));
            insert.ExecuteNonQuery();
            definitions.Add((id, version), source);
        }
        catch
        {
            Host.Registry.DeregisterWorkflow(definition.Id, definition.Version);
            throw;
        }
        return new { id, version };
    }

    /// <summary>Starts an instance using server-owned definition code and validated data, never caller-supplied type metadata.</summary>
    internal async Task<object> Start(JObject request)
    {
        var id = RequiredText(request, "definitionId");
        var version = RequiredVersion(request, "version");
        if (!definitions.ContainsKey((id, version))) throw new KeyNotFoundException("Definition version is not registered.");
        var definition = Host.Registry.GetDefinition(id, version);
        if (request["data"] is { Type: not JTokenType.Object and not JTokenType.Null })
            throw new ArgumentException("data must be a JSON object.");
        if (request["reference"] is { Type: not JTokenType.String and not JTokenType.Null })
            throw new ArgumentException("reference must be a string.");
        var data = request["data"] is JObject input
            ? JsonConvert.DeserializeObject(input.ToString(), definition.DataType)
            : Activator.CreateInstance(definition.DataType);
        if (data is null) throw new ArgumentException("Workflow data cannot be null.");
        return new { id = await Host.StartWorkflow(id, version, data, request.Value<string>("reference")) };
    }

    /// <summary>Returns bounded instance summaries, optionally matching a correlation reference to reconcile uncertain submissions.</summary>
    internal async Task<object> Instances(int skip, int take, string? reference)
    {
        await using var database = new SqliteContextFactory(connectionString).Build();
        var query = database.Set<PersistedWorkflow>().AsQueryable();
        if (reference is not null) query = query.Where(item => item.Reference == reference);
        return new
        {
            total = await query.CountAsync(), skip, take,
            items = await query.OrderByDescending(item => item.CreateTime).ThenBy(item => item.PersistenceId).Skip(skip).Take(take)
                .Select(item => new { id = item.InstanceId, definitionId = item.WorkflowDefinitionId, item.Version, item.Status, item.CreateTime, item.CompleteTime, item.NextExecution, item.Reference }).ToArrayAsync()
        };
    }

    /// <summary>Gets durable pointers, shared data, failures, subscriptions and the exact definition used by an instance.</summary>
    internal async Task<object> Snapshot(string id)
    {
        var instance = await RequireInstance(id);
        await using var database = new SqliteContextFactory(connectionString).Build();
        return new
        {
            instance,
            definition = definitions[(instance.WorkflowDefinitionId, instance.Version)].DeepClone(),
            stepDefinitions = Host.Registry.GetDefinition(instance.WorkflowDefinitionId, instance.Version).Steps
                .Select(step => new { step.Id, step.ExternalId, step.Name }).ToArray(),
            errors = await database.Set<PersistedExecutionError>().Where(item => item.WorkflowId == instance.Id)
                .OrderByDescending(item => item.ErrorTime).Take(100).ToArrayAsync(),
            subscriptions = await database.Set<PersistedSubscription>().Where(item => item.WorkflowId == instance.Id).ToArrayAsync()
        };
    }

    /// <summary>Rejects nonexistent or malformed IDs before calling native controller methods that expect stored instances.</summary>
    private async Task<WorkflowInstance> RequireInstance(string id)
    {
        if (!Guid.TryParse(id, out var guid)) throw new ArgumentException("Invalid instance ID.");
        await using var database = new SqliteContextFactory(connectionString).Build();
        if (!await database.Set<PersistedWorkflow>().AnyAsync(item => item.InstanceId == guid))
            throw new KeyNotFoundException("Instance not found.");
        return await Host.PersistenceStore.GetWorkflowInstance(id);
    }

    /// <summary>Uses native locking and lifecycle behavior; retry deliberately resumes only suspended instances.</summary>
    internal async Task<object> Change(string id, string action)
    {
        var instance = await RequireInstance(id);
        if (instance.Status is WorkflowStatus.Complete or WorkflowStatus.Terminated)
            throw new InvalidOperationException("A completed or terminated instance cannot be changed.");
        var changed = action switch
        {
            "suspend" => await Host.SuspendWorkflow(instance.Id),
            "resume" or "retry" => await Host.ResumeWorkflow(instance.Id),
            "terminate" => await Host.TerminateWorkflow(instance.Id),
            _ => throw new ArgumentException("Unknown instance action.")
        };
        if (!changed) throw new InvalidOperationException("The instance state does not allow this action, or it is busy. Refresh and retry.");
        return new { id = instance.Id, action };
    }

    /// <summary>Publishes durable external events immediately or at a caller-selected UTC time.</summary>
    internal async Task<object> Publish(JObject request)
    {
        var name = RequiredText(request, "name");
        var key = RequiredText(request, "key");
        var effective = request["effectiveDate"]?.ToObject<DateTimeOffset?>()?.UtcDateTime;
        await Host.PublishEvent(name, key, request["data"], effective);
        return new { name, key, effectiveDate = effective };
    }

    /// <summary>Lists persisted operational records with bounded pagination rather than maintaining a parallel event log.</summary>
    internal async Task<object> Records(string kind, int skip, int take)
    {
        await using var database = new SqliteContextFactory(connectionString).Build();
        return kind switch
        {
            "events" => new { skip, take, items = (object)await database.Set<PersistedEvent>().OrderByDescending(item => item.EventTime).ThenBy(item => item.PersistenceId).Skip(skip).Take(take).ToArrayAsync() },
            "subscriptions" => new { skip, take, items = (object)await database.Set<PersistedSubscription>().OrderBy(item => item.PersistenceId).Skip(skip).Take(take).ToArrayAsync() },
            "scheduled-commands" => new { skip, take, items = (object)await database.Set<PersistedScheduledCommand>().OrderBy(item => item.ExecuteTime).ThenBy(item => item.PersistenceId).Skip(skip).Take(take).ToArrayAsync() },
            _ => throw new ArgumentException("Unknown record kind.")
        };
    }

    /// <summary>Validates required textual fields without accepting objects as string-shaped success values.</summary>
    internal static string RequiredText(JObject source, string name) =>
        source[name] is JValue { Type: JTokenType.String } value && !string.IsNullOrWhiteSpace(value.Value<string>())
            ? value.Value<string>()! : throw new ArgumentException($"{name} must be a nonempty string.");

    /// <summary>Rejects fractional, string or out-of-range versions before invoking the DSL loader.</summary>
    private static int RequiredVersion(JObject source, string name) =>
        source[name] is JValue { Type: JTokenType.Integer } value && long.TryParse(value.ToString(), out var number) && number is > 0 and <= int.MaxValue
            ? (int)number : throw new ArgumentException($"{name} must be a positive 32-bit integer.");

    /// <summary>Stops worker scheduling before releasing storage ownership to another process.</summary>
    public void Dispose()
    {
        try { if (started) Host.Stop(); }
        finally
        {
            provider.Dispose();
            ownership.Dispose();
            started = false;
        }
    }
}
