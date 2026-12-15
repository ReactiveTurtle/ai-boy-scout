using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Api.Applications;

namespace TodoGraph.Api.Materials;

/// <summary>One-time destructive upgrade cleanup. No feedback runtime or replacement coordinator.</summary>
public sealed class SelfImprovementRetirement(TodoGraphDbContext db, IChatSessions chats,
    ISessionTransport transport, ArchivedSessionCleaner cleaner, ILogger<SelfImprovementRetirement> logger)
{
    public async Task RemoveAsync(CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        var connection = db.Database.GetDbConnection();
        var tables = (await ReadAsync(connection, "SELECT name FROM sqlite_master WHERE type='table'", token)).ToHashSet(StringComparer.Ordinal);
        if (!tables.Contains("process_feedback")) return; // Completed upgrade/fresh database: no recurring project/provider scans.
        var nativeIds = new HashSet<string>(StringComparer.Ordinal);
        var chatIds = new HashSet<Guid>();
        var obsoletePaths = new List<string>();
        async Task Native(string table, string sql)
        {
            if (tables.Contains(table)) nativeIds.UnionWith(await ReadAsync(connection, sql, token));
        }
        async Task Registered(string table, string column = "ChatId")
        {
            if (!tables.Contains(table) || !(await ReadAsync(connection, $"SELECT name FROM pragma_table_info('{table}')", token)).Contains(column, StringComparer.Ordinal)) return;
            foreach (var value in await ReadAsync(connection, $"SELECT DISTINCT \"{column}\" FROM \"{table}\" WHERE \"{column}\" IS NOT NULL", token))
                if (Guid.TryParse(value, out var id)) chatIds.Add(id);
        }
        await Native("process_feedback_workspaces", "SELECT CoordinatorSessionId FROM process_feedback_workspaces WHERE CoordinatorSessionId IS NOT NULL UNION SELECT WorkerSessionId FROM process_feedback_workspaces WHERE WorkerSessionId IS NOT NULL");
        await Native("process_feedback_events", "SELECT DISTINCT SessionId FROM process_feedback_events WHERE SessionId IS NOT NULL AND (Role IN ('Coordinator','Worker','ApplicationAuthor') OR (Role='System' AND Kind='Applied'))");
        await Native("application_panel_preparations", "SELECT SessionId FROM application_panel_preparations WHERE SessionId IS NOT NULL");
        await Native("stage_scripts_preparations", "SELECT SessionId FROM stage_scripts_preparations WHERE SessionId IS NOT NULL");
        await Native("process_versions", "SELECT SessionId FROM process_versions WHERE Origin='ai' AND SessionId IS NOT NULL");
        await Registered("process_feedback_follow_ups");
        await Registered("process_recovery_assessments");

        // Legacy launch authoring was a mode of this same feedback executor. Keep published
        // versions/profile and delete only preparation state/candidates under its reserved paths.
        foreach (var project in await db.Projects.AsNoTracking().ToArrayAsync(token))
        {
            var launch = Path.Combine(project.FullPath, ".todograph", "launch");
            var preparation = Path.Combine(launch, "preparation.json");
            var candidates = Path.Combine(launch, "preparations");
            if (!File.Exists(preparation) && !Directory.Exists(candidates)) continue;
            if (File.Exists(preparation))
            {
                ApplicationLaunchFiles.NoLinks(project.FullPath, preparation);
                ReadPreparation(preparation, project.Id, project.FullPath);
                obsoletePaths.Add(preparation);
            }
            if (Directory.Exists(candidates))
            {
                ApplicationLaunchFiles.NoLinks(project.FullPath, candidates); DemandNoLinks(candidates);
                foreach (var directory in Directory.EnumerateFileSystemEntries(candidates))
                {
                    if (!Directory.Exists(directory) || !Guid.TryParseExact(Path.GetFileName(directory), "N", out _))
                        throw new IOException("Unrecognized legacy candidate path; retirement did not delete it: " + directory);
                    var state = Path.Combine(directory, "repair-preparation.json");
                    if (File.Exists(state)) ReadPreparation(state, project.Id, project.FullPath);
                }
                var profile = Path.Combine(launch, "profile.json");
                if (File.Exists(profile))
                {
                    ApplicationLaunchFiles.NoLinks(project.FullPath, profile);
                    using var document = JsonDocument.Parse(File.ReadAllText(profile));
                    foreach (var (group, field) in new[] { ("services", "scriptPath"), ("files", "storagePath") })
                        if (document.RootElement.TryGetProperty(group, out var items) && items.ValueKind == JsonValueKind.Array)
                            foreach (var item in items.EnumerateArray())
                                if (item.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
                                    value.GetString()!.Replace('\\', '/').StartsWith(".todograph/launch/preparations/", StringComparison.OrdinalIgnoreCase))
                                    throw new IOException("The live launch profile still references a legacy candidate. Retirement will not break the running configuration: " + profile);
                }
                obsoletePaths.Add(candidates);
            }
        }

        // A feedback SOURCE session is task data, not a session owned by the retired feature.
        // In particular, never enumerate process_feedback.SessionId as a deletion source.
        var protectedNative = tables.Contains("process_run_stage_executions")
            ? (await ReadAsync(connection, "SELECT DISTINCT OpenCodeSessionId FROM process_run_stage_executions WHERE OpenCodeSessionId IS NOT NULL", token)).ToHashSet(StringComparer.Ordinal)
            : [];
        foreach (var (table, column) in new[] { ("task_analyses", "ChatId"), ("task_analysis_passes", "ChatId"),
            ("task_analysis_passes", "OutputRepairChatId"), ("task_supplements", "ChatId"), ("task_observations", "ChatId"),
            ("development_assignments", "ExecutorChatId") })
        {
            if (!tables.Contains(table) || !(await ReadAsync(connection, $"SELECT name FROM pragma_table_info('{table}')", token)).Contains(column, StringComparer.Ordinal)) continue;
            foreach (var value in await ReadAsync(connection, $"SELECT DISTINCT \"{column}\" FROM \"{table}\" WHERE \"{column}\" IS NOT NULL", token))
                if (Guid.TryParse(value, out var id)) chatIds.Remove(id);
        }
        foreach (var id in chatIds)
        {
            if (await chats.GetAsync(id, token) is null) continue; // Already deleted during an interrupted previous upgrade.
            using var native = await transport.ConnectChatAsync(id, token);
            nativeIds.Add(native.NativeSessionId);
        }
        nativeIds.ExceptWith(protectedNative);
        foreach (var id in nativeIds.Order(StringComparer.Ordinal))
            await cleaner.DeleteAsync(new(id, "Retired", null, null, null, [], "NotCollected"), token);
        logger.LogInformation("Retired self-improvement: removed {Count} owned native sessions; task source sessions were excluded.", nativeIds.Count);

        foreach (var path in obsoletePaths)
        {
            DemandNoLinks(path);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else File.Delete(path);
        }

        var root = Path.GetDirectoryName(Path.GetFullPath(connection.DataSource))!;
        foreach (var name in new[] { "repair-profiles", "repair-checks" })
        {
            var path = Path.Combine(root, name);
            if (!Directory.Exists(path)) continue;
            DemandNoLinks(path);
            Directory.Delete(path, recursive: true); // Only these two feature-owned directories; no archive/backup.
        }
        var grant = Path.Combine(root, "feedback-review-grant.json");
        if (File.Exists(grant)) { DemandNoLinks(grant); File.Delete(grant); }

        void ReadPreparation(string path, Guid projectId, string projectDirectory)
        {
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException("Legacy preparation is unexpectedly large: " + path);
            using var document = JsonDocument.Parse(File.ReadAllText(path)); var state = document.RootElement;
            if (!state.TryGetProperty("projectId", out var owner) || !owner.TryGetGuid(out var id) || id != projectId ||
                !state.TryGetProperty("projectDirectory", out var directory) || directory.ValueKind != JsonValueKind.String ||
                !Path.GetFullPath(directory.GetString()!).Equals(Path.GetFullPath(projectDirectory), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Legacy preparation ownership is not confirmed; file was not deleted: " + path);
            if (state.TryGetProperty("sessionId", out var session) && session.ValueKind == JsonValueKind.String) nativeIds.Add(session.GetString()!);
        }
    }

    private static void DemandNoLinks(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Retirement will not traverse a symbolic link: " + path);
        if (attributes.HasFlag(FileAttributes.Directory))
            foreach (var child in Directory.EnumerateFileSystemEntries(path)) DemandNoLinks(child);
    }

    private static async Task<string[]> ReadAsync(DbConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand(); command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(token);
        var values = new List<string>();
        while (await reader.ReadAsync(token)) if (!reader.IsDBNull(0)) values.Add(reader.GetString(0));
        return values.ToArray();
    }
}
