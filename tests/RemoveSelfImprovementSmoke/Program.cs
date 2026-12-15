using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Materials;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "remove-self-improvement", Guid.NewGuid().ToString("N")))).FullName;
await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + Path.Combine(root, "test.db")).Options);
await db.GetService<IMigrator>().MigrateAsync("20261126101532_AddApplicationComponentAttempts");
await db.Database.OpenConnectionAsync();
var definition = Definition.Create("Keep definition", "Keep original instructions");
definition.SetOpenCodeProfile("fixture/model", "Keep constraints", null);
var project = Project.Create("Keep project", root);
var task = project.CreateTask("Keep user task", []);
var reviewTask = project.CreateTask("Retired visual wait", []);
var continuationTask = project.CreateTask("Retired continuation", []);
var ordinaryWaitTask = project.CreateTask("Keep ordinary question", []);
foreach (var item in new[] { reviewTask, continuationTask, ordinaryWaitTask })
{
    item.StartProcess(definition);
    item.CompleteCurrentProcessStage(new(null, null, "Keep actual human question", "Keep original evidence", null));
}
task.StartProcess(definition);
var run = task.CurrentProcessRun!;
run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_preserved", "http://localhost/session/ses_preserved");
task.CompleteCurrentProcessStage(new(null, null, "Legacy wait", "Keep stage evidence", null));
db.Processes.Add(definition); db.Projects.Add(project); await db.SaveChangesAsync();
var source = ProcessTextCodec.Write(ProcessDefinition.From(definition));
db.ProcessVersions.Add(new() { ProcessId = definition.Id, Revision = 1, Origin = "ai", Summary = "Delete AI history", SourceText = source, SessionId = "ses_owned" });
db.ProcessVersions.Add(new() { ProcessId = definition.Id, Revision = 2, Origin = "manual", Summary = "Keep manual history", SourceText = source, SessionId = "ses_manual" });
await db.SaveChangesAsync();
var repository = new EfProcessRunRepository(db); await repository.SaveAsync(task.Id, run, default);
foreach (var item in new[] { reviewTask, continuationTask, ordinaryWaitTask })
    await repository.SaveAsync(item.Id, item.CurrentProcessRun!, default);
var review = reviewTask.CurrentProcessRun!;
await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_run_log_entries (ProcessRunId, Sequence, StageExecutionId, StageId, ExecutionNumber, Kind, Text) VALUES ({review.Id}, {review.TaskLog.Count + 1}, {review.CurrentStageExecutionId}, {review.CurrentStageId}, {1}, {"FeedbackWaitReviewRequested"}, {JsonSerializer.Serialize(new { interactionId = review.PendingInteractionId })})");
var continuation = continuationTask.CurrentProcessRun!;
await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE process_runs SET Status={"Running"}, CurrentUserPrompt=NULL, PendingInteractionId=NULL WHERE Id={continuation.Id}");
await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_run_log_entries (ProcessRunId, Sequence, StageExecutionId, StageId, ExecutionNumber, Kind, Text) VALUES ({continuation.Id}, {continuation.TaskLog.Count + 1}, {continuation.CurrentStageExecutionId}, {continuation.CurrentStageId}, {1}, {"InfrastructureRecoveryRequested"}, {"legacy continuation payload"})");
await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE process_runs SET Status = {"WaitingForFeedback"} WHERE Id = {run.Id}");
var retired = new[] { "process_feedback", "process_feedback_workspaces", "process_feedback_events", "process_feedback_follow_ups", "blocked_repair_reviews", "process_recovery_assessments", "process_recovery_authorizations", "process_recovery_scans", "process_recovery_candidates", "application_panel_preparations", "stage_scripts_preparations" };
// Seed real NOT NULL/FK-compatible legacy rows without keeping removed runtime entity classes.
foreach (var table in retired)
{
    await using var info = db.Database.GetDbConnection().CreateCommand(); info.CommandText = $"PRAGMA table_info(\"{table}\")";
    var columns = new List<(string Name, string Type, bool Required)>();
    await using (var reader = await info.ExecuteReaderAsync())
        while (await reader.ReadAsync()) columns.Add((reader.GetString(1), reader.GetString(2), reader.GetInt64(3) != 0 || reader.GetInt64(5) != 0));
    await using var insert = db.Database.GetDbConnection().CreateCommand();
    var included = columns.Where(c => c.Required || c.Name == "SessionId").ToArray();
    insert.CommandText = $"INSERT INTO \"{table}\" ({string.Join(',', included.Select(c => '"' + c.Name + '"'))}) VALUES ({string.Join(',', included.Select((_, i) => "@p" + i))})";
    for (var i = 0; i < included.Length; i++)
    {
        var c = included[i]; var parameter = insert.CreateParameter(); parameter.ParameterName = "@p" + i;
        parameter.Value = c.Name switch
        {
            "ProcessId" => definition.Id.ToString().ToUpperInvariant(), "ProjectId" => project.Id.ToString().ToUpperInvariant(),
            "TaskId" => task.Id.ToString().ToUpperInvariant(), "RunId" => run.Id.ToString().ToUpperInvariant(),
            "WorkId" => 1L, "AssessmentId" => Fixture.Assessment.ToString().ToUpperInvariant(),
            "Id" when c.Type == "TEXT" => Fixture.Assessment.ToString().ToUpperInvariant(),
            "SessionId" => "ses_owned", "Role" => "Coordinator", "Status" => "Completed",
            _ when c.Type == "INTEGER" => c.Name == "Id" ? 1L : 0L,
            _ => "legacy-data-to-delete",
        };
        insert.Parameters.Add(parameter);
    }
    await insert.ExecuteNonQueryAsync();
}
await db.Database.ExecuteSqlRawAsync("UPDATE process_feedback_workspaces SET CoordinatorSessionId='ses_owned'; UPDATE process_feedback SET SessionId='ses_preserved', Source='StageAgent';");
await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE process_feedback_follow_ups SET ChatId={Fixture.Chat}");
await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_run_log_entries (ProcessRunId, Sequence, StageExecutionId, StageId, ExecutionNumber, Kind, Text) VALUES ({run.Id}, {run.TaskLog.Count + 1}, {run.CurrentStageExecutionId}, {run.CurrentStageId}, {1}, {"FeedbackWaitRegistered"}, {"[1]"})");
Directory.CreateDirectory(Path.Combine(root, "repair-profiles"));
Directory.CreateDirectory(Path.Combine(root, "repair-checks"));
await File.WriteAllTextAsync(Path.Combine(root, "repair-profiles", "own.json"), "delete profile");
await File.WriteAllTextAsync(Path.Combine(root, "repair-checks", "own.log"), "delete report");
await File.WriteAllTextAsync(Path.Combine(root, "feedback-review-grant.json"), "delete grant");
await File.WriteAllTextAsync(Path.Combine(root, "unrelated.txt"), "keep");
var launch = Directory.CreateDirectory(Path.Combine(root, ".todograph", "launch")).FullName;
var candidate = Directory.CreateDirectory(Path.Combine(launch, "preparations", Guid.NewGuid().ToString("N"))).FullName;
Directory.CreateDirectory(Path.Combine(candidate, "files"));
await File.WriteAllTextAsync(Path.Combine(candidate, "files", "candidate.ps1"), "not published");
var state = JsonSerializer.Serialize(new { projectId = project.Id, projectDirectory = root, sessionId = "ses_owned" });
var preparation = Path.Combine(launch, "preparation.json");
await File.WriteAllTextAsync(preparation, state);
await File.WriteAllTextAsync(Path.Combine(candidate, "repair-preparation.json"), state);
var published = Directory.CreateDirectory(Path.Combine(launch, "versions", "keep-version")).FullName;
await File.WriteAllTextAsync(Path.Combine(published, "run.ps1"), "published script");
var profilePath = Path.Combine(launch, "profile.json");
var profile = "{\"services\":[{\"scriptPath\":\".todograph/launch/versions/keep-version/run.ps1\"}]}";
await File.WriteAllTextAsync(profilePath, profile);
var wire = new Fixture();
using var http = new HttpClient(wire);
var cleanup = new SelfImprovementRetirement(db, wire, wire, new ArchivedSessionCleaner(http,
    Options.Create(new OpenCodeServerOptions())), NullLogger<SelfImprovementRetirement>.Instance);
await File.WriteAllTextAsync(preparation, JsonSerializer.Serialize(new { projectId = Guid.NewGuid(), projectDirectory = root, sessionId = "ses_foreign" }));
try { await cleanup.RemoveAsync(default); throw new Exception("Unconfirmed preparation ownership was ignored"); }
catch (IOException) { }
Check(wire.Deleted.Count == 0 && File.Exists(preparation), "Ownership failure caused side effects");
await File.WriteAllTextAsync(preparation, state);
await File.WriteAllTextAsync(profilePath, "{\"services\":[{\"scriptPath\":\".todograph/launch/preparations/active/run.ps1\"}]}");
try { await cleanup.RemoveAsync(default); throw new Exception("Live candidate reference was ignored"); }
catch (IOException) { }
Check(wire.Deleted.Count == 0 && Directory.Exists(candidate), "Live profile preflight deleted required files or sessions");
await File.WriteAllTextAsync(profilePath, profile);
wire.Fail = true;
try { await cleanup.RemoveAsync(default); throw new Exception("Deletion failure was ignored"); }
catch (HttpRequestException) { }
Check(await Count("SELECT COUNT(*) FROM process_feedback") == 1, "Unacknowledged remote deletion erased the only durable ownership evidence");
Check(File.Exists(Path.Combine(root, "repair-profiles", "own.json")), "Local evidence erased before remote deletion was acknowledged");
Check(File.Exists(preparation) && Directory.Exists(candidate), "Launch preparation erased before remote deletion acknowledgement");
wire.Fail = false;
wire.RejectAcknowledgement = true;
try { await cleanup.RemoveAsync(default); throw new Exception("False deletion acknowledgement was ignored"); }
catch (InvalidOperationException) { }
Check(File.Exists(preparation) && await Count("SELECT COUNT(*) FROM process_feedback") == 1, "Unacknowledged deletion destroyed retry evidence");
wire.RejectAcknowledgement = false;
wire.FailAfterFirst = true;
try { await cleanup.RemoveAsync(default); throw new Exception("Partial deletion failure was ignored"); }
catch (HttpRequestException) { }
Check(wire.Deleted.Count == 1 && File.Exists(preparation), "Partial remote failure erased local recovery context");
wire.FailAfterFirst = false;
await cleanup.RemoveAsync(default);
Check(wire.Deleted.SetEquals(["ses_owned", "ses_registered"]), "Cleanup deleted a source task chat or missed an owned chat");
Check(!File.Exists(Path.Combine(root, "feedback-review-grant.json")) && !Directory.Exists(Path.Combine(root, "repair-profiles")) && !Directory.Exists(Path.Combine(root, "repair-checks")), "Feature-owned files remain");
Check(await File.ReadAllTextAsync(Path.Combine(root, "unrelated.txt")) == "keep", "Unrelated file changed");
Check(!File.Exists(preparation) && !Directory.Exists(Path.Combine(launch, "preparations")), "Launch authoring history/candidates remain");
Check(await File.ReadAllTextAsync(profilePath) == profile && await File.ReadAllTextAsync(Path.Combine(published, "run.ps1")) == "published script", "Published profile/script changed");
await db.Database.MigrateAsync();
Check(!db.Database.HasPendingModelChanges(), "Runtime schema differs from snapshot");
foreach (var table in retired) Check(await Count($"SELECT COUNT(*) FROM sqlite_master WHERE name='{table}' AND type='table'") == 0, "Retired table remains: " + table);
Check(await Count("SELECT COUNT(*) FROM pragma_table_info('task_analyses') WHERE name IN ('HandoffStatus','HandoffError','FeedbackId','FeedbackProcessId','HandedAt')") == 0, "Handoff data columns remain");
Check(await Count("SELECT COUNT(*) FROM process_versions WHERE Origin='ai'") == 0 && await Count("SELECT COUNT(*) FROM process_versions WHERE Origin='manual' AND Summary='Keep manual history'") == 1, "AI history remains or manual history was deleted");
Check(await Count("SELECT COUNT(*) FROM process_run_log_entries WHERE Kind IN ('FeedbackWaitRegistered','FeedbackWaitReviewRequested','InfrastructureRecoveryRequested') OR Text='[1]'") == 0, "Retired markers/data remain");
db.ChangeTracker.Clear();
var actual = await repository.GetForProjectTaskAsync(task.Id, default);
Check(actual?.Status == ProcessRunStatus.Blocked && actual.CurrentUserPrompt is null && actual.PendingInteractionId is null && actual.Error?.Contains("удалён", StringComparison.OrdinalIgnoreCase) == true, "Legacy wait was not safely blocked with a recovery explanation");
Check(actual!.TaskLog.Select(e => e.Sequence).SequenceEqual(Enumerable.Range(1, actual.TaskLog.Count)), "Scrubbing broke log sequence identities");
foreach (var item in new[] { reviewTask, continuationTask })
    Check((await repository.GetForProjectTaskAsync(item.Id, default))?.Status == ProcessRunStatus.Blocked, "Retired review/continuation was allowed to continue");
var ordinary = await repository.GetForProjectTaskAsync(ordinaryWaitTask.Id, default);
Check(ordinary?.Status == ProcessRunStatus.WaitingForUser && ordinary.CurrentUserPrompt == "Keep actual human question", "Ordinary user question was changed");
Check((await db.Projects.Include(p => p.Tasks).SingleAsync()).Tasks.Single(t => t.Id == task.Id).Description == "Keep user task" && (await db.Processes.SingleAsync()).Name == "Keep definition", "Unrelated user data changed");
var deletes = wire.Attempts;
await cleanup.RemoveAsync(default); await db.Database.MigrateAsync();
Check(wire.Attempts == deletes, "Completed retirement ran remote deletion again");
await using (var downgrade = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + Path.Combine(root, "downgrade.db")).Options))
{
    await downgrade.Database.MigrateAsync();
    await downgrade.GetService<IMigrator>().MigrateAsync("20261116160000_AddTaskAnalysisComment");
    Check(await downgrade.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM process_feedback_follow_ups").SingleAsync() == 0, "Schema rollback recreated removed history");
    Check(await downgrade.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM pragma_table_info('process_feedback_follow_ups') WHERE name IN ('DependsOnWorkId','SupersededByWorkId')").SingleAsync() == 0, "Historical raw DROP COLUMN could not remove restored inline FKs");
    await downgrade.Database.MigrateAsync();
    Check(await downgrade.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type='table' AND name='process_feedback_follow_ups'").SingleAsync() == 0, "Re-upgrade retained retired schema");
}
Console.WriteLine("PASS: destructive legacy upgrade, complete retired schema removal, no archived data, blocked old wait, preserved task/process/source session and log identities; bounded SessionManagement-adapter deletion, error/retry/idempotency and scoped file cleanup.");
Console.WriteLine("PASS: schema-only deep downgrade across repair FK columns and forward re-upgrade; no feature history restored.");
Console.WriteLine("Evidence: " + root);

async Task<long> Count(string sql)
{
    await using var command = db.Database.GetDbConnection().CreateCommand(); command.CommandText = sql;
    return Convert.ToInt64(await command.ExecuteScalarAsync());
}
static void Check(bool value, string message) { if (!value) throw new Exception(message); }

sealed class Fixture : HttpMessageHandler, IChatSessions, ISessionTransport
{
    public static readonly Guid Chat = Guid.Parse("d31cc3a1-4f20-41a5-88cf-e6202e27b4aa");
    public static readonly Guid Assessment = Guid.Parse("d31cc3a1-4f20-41a5-88cf-e6202e27b4ab");
    public bool Fail;
    public bool RejectAcknowledgement, FailAfterFirst;
    public int Attempts;
    public HashSet<string> Deleted { get; } = new(StringComparer.Ordinal);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Delete) throw new Exception("Cleanup must not create/continue/promote sessions");
        Attempts++;
        if (Fail || FailAfterFirst && Deleted.Count == 1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        if (RejectAcknowledgement) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("false") });
        if (!Deleted.Add(request.RequestUri!.AbsolutePath.Split('/').Last())) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("true") });
    }
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) => throw new Exception("No session creation");
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Task.FromResult<ChatInfo?>(new(id, "Owned retirement fixture", Environment.CurrentDirectory));
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new Exception("No message export/archive");
    public string RegistrationPath => "fixture";
    public Uri RegisteredAddress() => new("http://127.0.0.1:1");
    public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<IRegisteredChatConnection> ConnectChatAsync(Guid id, CancellationToken token) => Task.FromResult<IRegisteredChatConnection>(new Connection(id));
    public HttpMessageHandler CreateProtocolHandler() => throw new NotSupportedException();
    sealed class Connection(Guid id) : IRegisteredChatConnection
    {
        public Guid ChatId => id;
        public string NativeSessionId => "ses_registered";
        public HttpClient Client => throw new NotSupportedException();
        public string Version => "fixture";
        public int ProcessId => 0;
        public void Dispose() { }
    }
}
