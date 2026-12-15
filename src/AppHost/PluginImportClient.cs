using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Plugins;
using TodoGraph.Api.RepositoryReviews;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Plugins.Host;

/// <summary>Offline updater-only mode. No builder, provider/session bootstrap, plugin discovery or DLL execution.</summary>
internal static class PluginImportClient
{
    internal static string ConfiguredDatabase()
    {
        var value = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
        return Path.GetFullPath(string.IsNullOrWhiteSpace(value)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "todo-graph.db") : value);
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var values = Parse(args);
            var source = values["--source"];
            PluginImportSnapshotStore.Literal(source);
            if (source != "repository-review-v1") throw new ArgumentException("Unknown historical source key; no package code or hooks are accepted.");
            var recipient = values["--recipient"]; PluginImportSnapshotStore.Literal(recipient);
            if (!Guid.TryParseExact(values["--operation-id"], "D", out var operation) || operation == Guid.Empty) throw new ArgumentException("A non-empty UUID operation-id is required.");
            Guid? owner = values.TryGetValue("--owner-project", out var rawOwner) ? Guid.Parse(rawOwner) : null;
            if (owner is not null) throw new UnauthorizedAccessException("This historical source is global and cannot be assigned to a project-owned recipient.");
            var database = ConfiguredDatabase();
            if (values.TryGetValue("--database", out var requested) && !SamePath(database, requested)) throw new UnauthorizedAccessException("Database must match the actual host TODO_GRAPH_DB/default configuration.");
            PluginImportSnapshotStore.Plain(Path.Combine(PluginImportSnapshotStore.ConfiguredDataRoot(database), Path.GetFileName(database)));
            if (!File.Exists(database)) throw new IOException("Configured legacy database is missing, not an empty archive.");
            var repository = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
            var admission = DemandAdmission(repository, operation, recipient, owner, source, database);
            PluginImportSnapshotStore.Installation(admission.PackageDirectory, recipient, owner);
            // A second local port check is evidence in addition to the updater's exact process stop.
            using (var port = new TcpListener(IPAddress.Loopback, 5207)) { port.Start(); port.Stop(); }
            await using var host = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>()
                .UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = database, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false }.ToString()).Options);
            // Neutral registry of historical schema keys, not recipient plugin IDs/routes/classes.
            var archive = await new LegacyRepositoryReviewMigration(host).ExportAsync(CancellationToken.None);
            // Recheck mutable admission before the only durable side effect.
            DemandAdmission(repository, operation, recipient, owner, source, database);
            PluginImportSnapshotStore.Installation(admission.PackageDirectory, recipient, owner);
            // Read only ordinary host configuration, not package metadata; no host/provider bootstrap.
            var configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .AddJsonFile("appsettings." + (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production") + ".json", optional: true)
                .AddEnvironmentVariables().Build();
            var receipt = await PluginImportSnapshotStore.FromConfiguration(configuration, database).AssignAsync(recipient, owner, null, operation,
                new PluginImportSnapshot(source, archive.SourceId, archive.Sha256, archive.Json), CancellationToken.None);
            Console.WriteLine(JsonSerializer.Serialize(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            return 0;
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        {
            Console.Error.WriteLine("Import preparation failed; archive/partial snapshots retained: " + error.Message);
            return 1;
        }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        if (args.Length < 1 || args[0] != "prepare" || args.Length % 2 != 1) throw new ArgumentException("Use plugin-import prepare --source <key> --recipient <id> --operation-id <UUID> [--owner-project <guid>] [--database <configured-db>]. Invoke only through the protected explicit updater option.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
            if (args[i] is not ("--source" or "--recipient" or "--operation-id" or "--owner-project" or "--database") || !values.TryAdd(args[i], args[i + 1])) throw new ArgumentException("Unknown/duplicate import option.");
        foreach (var key in new[] { "--source", "--recipient", "--operation-id" }) if (!values.ContainsKey(key)) throw new ArgumentException("Missing " + key);
        return values;
    }

    private static Admission DemandAdmission(string repository, Guid operation, string recipient, Guid? owner, string source, string database)
    {
        var session = Environment.GetEnvironmentVariable("BOY_SCOUT_UPDATE_SESSION");
        if (string.IsNullOrWhiteSpace(session) || Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION") != session ||
            Environment.GetEnvironmentVariable("BOY_SCOUT_UPDATE_MODE") != "Exclusive") throw new UnauthorizedAccessException("Import requires the standard updater holding both Exclusive update and build/test locks after confirmed application stop.");
        var artifacts = Path.Combine(repository, "artifacts");
        var file = Path.Combine(artifacts, "plugin-installation", operation.ToString("N"), "import-admission.json");
        var admission = ReadLocked<Admission>(file);
        if (admission.OperationId != operation || admission.Recipient != recipient || admission.OwnerProjectId != owner || admission.Source != source ||
            admission.SessionId != session || !SamePath(admission.Database, database) || !admission.ApplicationStopped ||
            string.IsNullOrWhiteSpace(admission.Secret) || admission.Secret != Environment.GetEnvironmentVariable("TODOGRAPH_IMPORT_ADMISSION_SECRET"))
            throw new UnauthorizedAccessException("Import is not bound to the active updater's stopped-app admission.");
        var update = ReadLocked<LockOwner>(Path.Combine(artifacts, "todograph-update.lock"));
        var verify = ReadLocked<LockOwner>(Path.Combine(artifacts, "build-test.lock"));
        if (update.SessionId != session || verify.SessionId != session || update.Mode != "Exclusive" || verify.Mode != "Exclusive" ||
            update.ProcessId != admission.ProcessId || verify.ProcessId != admission.ProcessId || update.HostName != Environment.MachineName || verify.HostName != Environment.MachineName)
            throw new UnauthorizedAccessException("Import admission does not belong to the currently held standard locks.");
        using var process = Process.GetProcessById(admission.ProcessId);
        if (process.HasExited) throw new UnauthorizedAccessException("Updater admission owner has exited.");
        var transaction = Path.GetDirectoryName(file)!;
        var expectedPackage = Path.Combine(transaction, "package");
        if (!SamePath(admission.PackageDirectory, expectedPackage)) throw new UnauthorizedAccessException("Recipient must be the updater's immutable prepared package, not an arbitrary path.");
        return admission;
    }

    private static T ReadLocked<T>(string file)
    {
        PluginImportSnapshotStore.Plain(file);
        // An environment flag or leftover metadata alone never establishes a held lock.
        var held = false;
        try { using var writable = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite); }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33) { held = true; }
        if (!held) throw new UnauthorizedAccessException("Updater admission/standard lock is not actively held: " + file);
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (input.Length > 65536) throw new InvalidDataException("Oversized updater admission metadata.");
        return JsonSerializer.Deserialize<T>(input, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidDataException("Invalid updater admission metadata.");
    }
    private static bool SamePath(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private sealed record Admission(Guid OperationId, string Recipient, Guid? OwnerProjectId, string Source, string Database,
        string PackageDirectory, string SessionId, int ProcessId, bool ApplicationStopped, string Secret);
    private sealed record LockOwner(string SessionId, int ProcessId, string HostName, string Mode);
}
