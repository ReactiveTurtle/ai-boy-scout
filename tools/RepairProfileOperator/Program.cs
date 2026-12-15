using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Feedback.Recovery;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var repository = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
if (!File.Exists(Path.Combine(repository, "BoyScout.sln"))) throw new InvalidOperationException("Repository root not found.");
var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2");
var trust = Path.Combine(local, "repair-profiles");
if (args is ["check-helper", var helperFile, var worktreeDirectory, var fixtureOutput])
{
    await VerifyHelper(Path.GetFullPath(helperFile), Path.GetFullPath(worktreeDirectory), Path.GetFullPath(fixtureOutput));
    return;
}
var id = args.Length >= 2 && long.TryParse(args[1], out var value) && value > 0 ? value : throw new ArgumentException("Usage: configure workId revision projectId taskId | verify workId");
await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(local, "todo-graph.db"), Mode = SqliteOpenMode.ReadOnly }.ToString());
await connection.OpenAsync();
await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite(connection).Options);
var work = await db.ProcessFeedbackFollowUps.AsNoTracking().SingleAsync(row => row.Id == id && row.Kind == "InfrastructureRepair");
var store = new ApplicationProfileStore(Path.Combine(local, "application-profiles"));
string Quote(string text) => "'" + text.Replace("'", "''") + "'";
if (args[0] == "configure" && args.Length == 5)
{
    if (work.Revision != int.Parse(args[2]) || work.Status != "PendingProfile" || work.Attempt != 0 || work.ChatId is not null || work.ProfileId is not null)
        throw new InvalidOperationException("Work is changed or already started; no profile written.");
    var project = await db.Projects.AsNoTracking().Include(project => project.Tasks).SingleAsync(project => project.Id == Guid.Parse(args[3]));
    var task = project.Tasks.Single(task => task.Id == Guid.Parse(args[4]) && !task.IsArchived);
    var sourceIds = (JsonSerializer.Deserialize<TodoGraph.Infrastructure.Persistence.Entities.ProcessFeedbackRecord[]>(work.SourceContext, json) ?? [])
        .Where(source => source.RunId is not null && source.ProcessId == work.ProcessId).Select(source => source.RunId!.Value).ToArray();
    if (!await db.ProcessRuns.AnyAsync(run => sourceIds.Contains(run.Id) && run.ProjectTaskId == task.Id && run.ProcessId == work.ProcessId))
        throw new InvalidOperationException("Project/task is not an authoritative source of this work.");
    var application = store.Read(project);
    var checkerFolder = Path.Combine(local, "repair-checkers", id.ToString()); Directory.CreateDirectory(checkerFolder);
    var checker = Path.Combine(checkerFolder, "verify-preflight.ps1");
    var projectFile = Path.Combine(repository, "tools", "RepairProfileOperator", "RepairProfileOperator.csproj");
    var script = "$ErrorActionPreference = 'Stop'\n" +
        "& dotnet run --project " + Quote(projectFile) + " -- verify " + id + "\nexit $LASTEXITCODE\n";
    if (File.Exists(checker) && await File.ReadAllTextAsync(checker) != script) throw new InvalidOperationException("Existing checker differs; inspect it rather than overwrite.");
    if (!File.Exists(checker)) await File.WriteAllTextAsync(checker, script);
    var files = new List<RepairFile>();
    foreach (var (alias, relative) in new[] { ("feedback-boundary", "src/TodoGraph.Api/Feedback/ProcessFeedbackAgentAccess.cs"),
        ("stage-handoff", "src/TodoGraph.Api/OpenCode/OpenCodeSessionClient.cs"), ("application-boundary", "src/TodoGraph.Api/Applications/TaskApplicationAgentAccess.cs") })
        files.Add(new(alias, Path.Combine(repository, relative), false));
    var profile = new TrustedRepairProfile("work-" + id + "-preflight", work.ProcessId, true, project.FullPath, files,
        checker, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(checker))), [])
    { WorkGrants = [new(work.Id, work.Revision, TrustedRepairProfiles.PlanFingerprint(work))],
        Application = new(project.Id, task.Id, application.Version, "Preflight"), AutomaticTaskRecovery = false };
    var serialized = JsonSerializer.Serialize(profile, json);
    Directory.CreateDirectory(trust); var target = Path.Combine(trust, "work-" + id + ".json");
    if (File.Exists(target) && await File.ReadAllTextAsync(target) != serialized) throw new InvalidOperationException("Existing profile differs; no overwrite performed.");
    if (!File.Exists(target))
    {
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllTextAsync(temporary, serialized); File.Move(temporary, target); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    if (new TrustedRepairProfiles(trust).FindForWork(work)?.Profile.Id != profile.Id) throw new InvalidOperationException("Written profile did not match exact work plan.");
    Console.WriteLine(JsonSerializer.Serialize(new { configured = true, work.Id, work.Revision, profileId = profile.Id, projectId = project.Id, taskId = task.Id,
        purpose = "Preflight", target, automaticTaskRecovery = false, note = "Host-only trust write, SQLite opened read-only; no runtime operations." }, json));
    return;
}
if (args[0] != "verify" || args.Length != 2) throw new ArgumentException("Unsupported operator command.");
var lease = new TrustedRepairProfiles(trust).FindForWork(work) ?? throw new InvalidOperationException("No exact profile.");
var grant = lease.Profile.Application ?? throw new InvalidOperationException("No application scope.");
if (grant.Purpose != "Preflight" || work.Status != "Checking" || work.Attempt < 1 || lease.Revision != work.ProfileRevision || lease.Profile.Id != work.ProfileId)
    throw new InvalidOperationException("Verifier is not bound to the current preflight checking attempt.");
var owner = await db.Projects.AsNoTracking().Include(project => project.Tasks).SingleAsync(project => project.Id == grant.ProjectId);
var selected = owner.Tasks.Single(task => task.Id == grant.TaskId && !task.IsArchived);
var original = store.Read(owner);
if (original.Version != grant.ProfileVersion) throw new InvalidOperationException("Profile changed.");
var selectedWorktree = await RepairApplicationTools.WorktreeAsync(new TodoGraph.Infrastructure.Persistence.Repositories.EfProcessRunRepository(db), selected, CancellationToken.None);
var state = ApplicationProfileStore.ReadRepairPreparation(owner, RepairApplicationTools.PreparationId(work)) ?? throw new InvalidOperationException("No durable preparation.");
if (state.Status != "Ready" || state.RepairWorkId != work.Id || state.RepairAttempt != work.Attempt || state.RepairPlanSha256 != TrustedRepairProfiles.PlanFingerprint(work))
    throw new InvalidOperationException("Preparation is stale/not ready.");
RepairApplicationTools.ValidateCandidate(state, original, state.DraftProfile!);
if (!ApplicationLaunchFiles.SameContents(state.DraftProfile!.Files, ApplicationLaunchFiles.Collect(owner.FullPath, state.Id)))
    throw new InvalidOperationException("Candidate bytes changed after author result.");
var helper = Path.Combine(ApplicationLaunchFiles.AuthorDirectory(owner.FullPath, state.Id), "preflight", "Invoke-Preflight.ps1");
var output = Path.Combine(local, "repair-checks", $"preflight-{work.Id}-{work.Attempt}-{Guid.NewGuid():N}"); Directory.CreateDirectory(output);
await VerifyHelper(helper, selectedWorktree, output);

async Task VerifyHelper(string helper, string worktree, string output)
{
using var locked = File.Open(helper, FileMode.Open, FileAccess.Read, FileShare.Read);
Directory.CreateDirectory(output);
// AST inspection is a fail-closed guard, not a claim of an OS sandbox. The host chooses this exact helper and fixed arguments.
var astCheck = Path.Combine(output, "inspect.ps1");
await File.WriteAllTextAsync(astCheck, """
param([string]$Helper)
$ErrorActionPreference='Stop'
$tokens=$null; $errors=$null
$ast=[System.Management.Automation.Language.Parser]::ParseFile($Helper,[ref]$tokens,[ref]$errors)
if ($errors.Count -gt 0) { throw 'Preflight helper syntax rejected' }
if ($ast.ScriptRequirements -and ($ast.ScriptRequirements.RequiredModules.Count -gt 0 -or $ast.ScriptRequirements.RequiredAssemblies.Count -gt 0)) { throw 'Preflight module/assembly loading rejected' }
if ($ast.FindAll({param($n) $n -is [System.Management.Automation.Language.UsingStatementAst]},$true).Count -gt 0) { throw 'Preflight using/module directives rejected' }
foreach($attribute in $ast.FindAll({param($n) $n -is [System.Management.Automation.Language.AttributeAst]},$true)) {
  if ($attribute.TypeName.FullName -notin @('Parameter','ValidateSet','ValidateRange','ValidateNotNullOrEmpty','CmdletBinding')) { throw 'Preflight attribute rejected' }
}
$allowed=@('Get-Content','Test-Path','Join-Path','ConvertFrom-Json','ConvertTo-Json','Write-Output','Write-Error','ForEach-Object','Where-Object','Select-Object','Sort-Object','Get-ChildItem','Split-Path','Resolve-Path')
$functions=@($ast.FindAll({param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst]},$true) | ForEach-Object {$_.Name})
foreach($call in $ast.FindAll({param($n) $n -is [System.Management.Automation.Language.CommandAst]},$true)) {
  $name=$call.GetCommandName()
  if (!$name -or ($name -notin $allowed -and $name -notin $functions) -or $call.InvocationOperator -ne 'Unknown') { throw 'Preflight command is outside read-only contract' }
}
foreach($call in $ast.FindAll({param($n) $n -is [System.Management.Automation.Language.InvokeMemberExpressionAst]},$true)) {
  if ($call.Member.Value -notin @('ReadAllText','Exists','Contains','StartsWith','EndsWith','Equals','ToLowerInvariant','ToUpperInvariant','IsNullOrWhiteSpace','IsNullOrEmpty','Trim','Replace','Split','Join','GetFullPath','Combine','TryParse')) { throw 'Preflight member invocation rejected' }
}
if ($ast.FindAll({param($n) $n -is [System.Management.Automation.Language.TypeDefinitionAst] -or $n -is [System.Management.Automation.Language.RedirectionAst]},$true).Count -gt 0) { throw 'Preflight types/redirection rejected' }
""");
var names = new[] { "UI", "ExtranetApi", "InternalApi", "PublicApi" };
async Task<string> Invoke(string scriptPath, params string[] arguments)
{
    var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
    { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
    var command = "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[System.Text.Encoding]::UTF8; & " + Quote(scriptPath) +
        string.Concat(arguments.Select(argument => argument is "-Mode" or "-InputPath" or "-Worktree" or "-Helper" ? " " + argument : " " + Quote(argument))) +
        "; if ($LASTEXITCODE) { exit $LASTEXITCODE }";
    foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command }) start.ArgumentList.Add(arg);
    using var child = Process.Start(start) ?? throw new InvalidOperationException("Read-only checker did not start.");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
    try { await child.WaitForExitAsync(timeout.Token); }
    finally { if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); } }
    var text = await stdout; _ = await stderr;
    if (child.ExitCode != 0 || text.Length > 32768) throw new InvalidOperationException("Read-only preflight check failed; raw output omitted to avoid secret disclosure.");
    return text;
}
_ = await Invoke(astCheck, "-Helper", helper);
foreach (var scenario in new[] { "all-good", "late-usersecrets-enabled", "source-unavailable", "effective-unknown", "settings-unknown", "settings-unavailable", "connection-unknown", "connection-unavailable", "one-enabled" })
{
    var components = names.Select((name, index) => new { name,
        configurationSources = new[] { new { name = "json", available = true, sentryDisabled = (bool?)false },
            new { name = "environment", available = true, sentryDisabled = (bool?)true },
            new { name = "UserSecrets", available = scenario != "source-unavailable" || index != 0,
                sentryDisabled = scenario == "effective-unknown" && index == 0 ? (bool?)null : !(scenario == "late-usersecrets-enabled" || scenario == "one-enabled" && index == 2) } },
        settingsReady = scenario == "settings-unknown" && index == 1 ? (bool?)null : !(scenario == "settings-unavailable" && index == 1),
        nativeConnectionsVerified = scenario == "connection-unknown" && index == 3 ? (bool?)null : !(scenario == "connection-unavailable" && index == 3) }).ToArray();
    var input = Path.Combine(output, scenario + ".json"); await File.WriteAllTextAsync(input, JsonSerializer.Serialize(new { components }, json));
    using var result = JsonDocument.Parse(await Invoke(helper, "-Mode", "Fixture", "-InputPath", input, "-Worktree", worktree));
    Validate(result.RootElement, scenario == "all-good");
    foreach (var row in result.RootElement.GetProperty("components").EnumerateArray())
    {
        var name = row.GetProperty("name").GetString();
        var expectedSentry = scenario is "source-unavailable" or "effective-unknown" && name == "UI" ? "Unknown" : scenario == "late-usersecrets-enabled" || scenario == "one-enabled" && name == "InternalApi" ? "Enabled" : "Disabled";
        if (row.GetProperty("sentry").GetString() != expectedSentry) throw new InvalidOperationException("Source precedence or unknown-state fixture failed.");
        if (scenario == "settings-unknown" && name == "ExtranetApi" && row.GetProperty("settings").GetString() != "Unknown" ||
            scenario == "connection-unknown" && name == "PublicApi" && row.GetProperty("nativeConnections").GetString() != "Unknown")
            throw new InvalidOperationException("Unknown fixture was promoted to readiness.");
        if (scenario == "settings-unavailable" && name == "ExtranetApi" && row.GetProperty("settings").GetString() != "Unavailable" ||
            scenario == "connection-unavailable" && name == "PublicApi" && row.GetProperty("nativeConnections").GetString() != "Unavailable")
            throw new InvalidOperationException("Unavailable fixture was promoted to readiness.");
    }
}
using var actual = JsonDocument.Parse(await Invoke(helper, "-Mode", "ReadOnly", "-Worktree", worktree));
Validate(actual.RootElement, false); // This worktree has no independently confirmed effective/native probe; never accept fake readiness.
await File.WriteAllTextAsync(Path.Combine(output, "read-only-result.json"), actual.RootElement.GetRawText());
Console.WriteLine(JsonSerializer.Serialize(new { capabilityVerified = true, runtimeReadinessVerified = false, sentryDisablementVerified = false,
    fixtures = 9, actualReadOnlyGate = false, evidenceDirectory = output, notice = "Проверено поведение read-only инструментария. UNKNOWN не открывает gate; Sentry и исходная задача этим не исправлены." }, json));
void Validate(JsonElement result, bool ready)
{
    if (result.GetProperty("schemaVersion").GetInt32() != 1 || result.GetProperty("ready").GetBoolean() != ready ||
        result.EnumerateObject().Count() != 3 || result.GetProperty("components").GetArrayLength() != 4) throw new InvalidOperationException("Invalid preflight result contract/readiness.");
    var rows = result.GetProperty("components").EnumerateArray().ToArray();
    if (!names.ToHashSet(StringComparer.Ordinal).SetEquals(rows.Select(row => row.GetProperty("name").GetString()!))) throw new InvalidOperationException("Preflight composition mismatch.");
    foreach (var row in rows)
    {
        if (row.EnumerateObject().Count() != 5 || row.GetProperty("settings").GetString() is not ("Ready" or "Unknown" or "Unavailable") ||
            row.GetProperty("nativeConnections").GetString() is not ("Verified" or "Unknown" or "Unavailable") || row.GetProperty("sentry").GetString() is not ("Disabled" or "Enabled" or "Unknown"))
            throw new InvalidOperationException("Invalid component state.");
        var reason = row.GetProperty("reason").GetString();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000 || Regex.IsMatch(reason, @"(?i)(password|token|dsn|cookie)\s*[:=]\s*\S")) throw new InvalidOperationException("Unbounded or secret-bearing preflight explanation rejected.");
    }
}
}
