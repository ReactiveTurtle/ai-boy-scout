using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TodoGraph.Api.Workshop;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.PluginSupport;

internal static class WorkshopJournalSmoke
{
    public static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/plugin-workshop", "journal-" + Guid.NewGuid().ToString("N")));
        var data = Path.Combine(output, "real-data"); Directory.CreateDirectory(data);
        var alias = Path.Combine(output, "configured-data"); await Junction(alias, data, token);
        var database = Path.Combine(alias, "test.db");
        await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + database).Options);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE preserved_history (value TEXT NOT NULL); INSERT INTO preserved_history VALUES ('USER HISTORY');", token);
        var before = await ReadHistory();
        var chatId = Guid.NewGuid(); var turnId = Guid.NewGuid();
        var old = Path.Combine(alias, "workshop-file-receipts", chatId.ToString("N"), turnId.ToString("N"));
        await Denied(() => { PluginGit.DemandPlain(old); return Task.CompletedTask; });
        var journal = WorkshopVerification.Journal(db, chatId, turnId);
        Check(PluginGit.Same(journal, Path.Combine(data, "workshop-file-receipts", chatId.ToString("N"), turnId.ToString("N"))), "Journal uses only the actual configured host data root");
        var root = Path.Combine(output, "platform"); Directory.CreateDirectory(root);
        var project = Project.Create("Owned journal fixture", root);
        var catalog = new WorkshopPluginCatalog(new WorkshopOwners(new Projects(project), new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = root }).Build()));
        await using var tools = new WorkshopFileTools(catalog, journal, ct => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask);
        await Rules(tools, token);
        var createId = Guid.NewGuid(); var receipt = await tools.CreateAsync(createId, "todograph", "journal-probe", "Проверка host-журнала", token);
        Check(receipt.State == "Completed" && File.Exists(Path.Combine(root, "src/Plugins/Optional/journal-probe/plugin.json")), "Actual source creation succeeds with relocated host data");
        var replay = await tools.CreateAsync(createId, "todograph", "journal-probe", "Проверка host-журнала", token);
        Check(replay.State == "Completed" && Directory.GetFiles(journal, "*.json").Length == 1, "Original creation receipt replays without duplicate mutations");
        Check(MutationJournal.Read(old, createId)?.State == "Completed", "Alias and canonical journal expose the same retained receipt; no data migration");
        var after = await ReadHistory();
        Check(before == after && after == "USER HISTORY", "Database/history rows unchanged by path resolution and package creation");
        var outside = Path.Combine(output, "outside"); Directory.CreateDirectory(outside);
        await Junction(Path.Combine(root, "src/Plugins/Optional/source-link"), outside, token);
        await Denied(() => tools.CreateAsync(Guid.NewGuid(), "todograph", "source-link", "Не разрешать source-ссылку", token));
        Check(!Directory.EnumerateFileSystemEntries(outside).Any(), "Source junction is still rejected without any external writes");
        var nestedData = Path.Combine(output, "nested-data"); Directory.CreateDirectory(nestedData);
        await Junction(Path.Combine(nestedData, "workshop-file-receipts"), outside, token);
        await using var nestedDb = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + Path.Combine(nestedData, "test.db")).Options);
        var nestedJournal = WorkshopVerification.Journal(nestedDb, Guid.NewGuid(), Guid.NewGuid());
        await using var nested = new WorkshopFileTools(catalog, nestedJournal, ct => Task.FromResult<IDisposable>(new Nothing()), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask);
        await Rules(nested, token);
        await Denied(() => nested.CreateAsync(Guid.NewGuid(), "todograph", "nested-probe", "Не разрешать вложенную ссылку", token));
        Check(!Directory.Exists(Path.Combine(root, "src/Plugins/Optional/nested-probe")) && !Directory.EnumerateFileSystemEntries(outside).Any(), "Only configured root is resolved, not journal children");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, reproducedOldDenial = true, created = true,
            exactReplay = true, historyUnchanged = true, sourceJunctionDenied = true, nestedJournalJunctionDenied = true, installed = false }), token);
        Console.WriteLine("PASS workshop journal: actual create/replay with configured host data junction, preserved history, source/nested journal junctions still denied. " + output);
        async Task<string?> ReadHistory()
        {
            await db.Database.OpenConnectionAsync(token);
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT group_concat(value, '|') FROM preserved_history";
                return (string?)await command.ExecuteScalarAsync(token);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
    }
    public static async Task Junction(string alias, string target, CancellationToken token)
    {
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "/c", "mklink", "/J", Path.GetFullPath(alias), Path.GetFullPath(target) }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token); Check(process.ExitCode == 0, await stdout + await stderr);
    }
    private static async Task Rules(WorkshopFileTools tools, CancellationToken token)
    {
        var offset = 0;
        do { var page = JsonSerializer.SerializeToNode(await tools.RulesAsync("todograph", token, offset))!; if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>(); } while (true);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Denied(Func<Task> action) { try { await action(); } catch (InvalidOperationException) { return; } throw new Exception("Expected source/journal guard denial"); }
    private sealed class Nothing : IDisposable { public void Dispose() { } }
    private sealed class Projects(Project project) : IProjectRepository
    {
        public Task<IReadOnlyList<Project>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<Project>>([project]);
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken token) => Task.FromResult(id == project.Id ? project : null);
        public Task AddAsync(Project item, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken token) => throw new NotSupportedException();
    }
}
