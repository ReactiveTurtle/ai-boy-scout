using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Workshop;
using TodoGraph.Plugins.Host;

internal static class WorkshopDeploymentSmoke
{
    private static readonly TaskCompletionSource draining = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TaskCompletionSource releaseDrain = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static int opened;

    internal static IWorkshopAuthoring ProtectDrain(IWorkshopAuthoring inner) => new Authoring(inner);
    private sealed class Authoring(IWorkshopAuthoring inner) : IWorkshopAuthoring
    {
        public async Task<IWorkshopAuthoringLease> OpenAsync(TodoGraph.Infrastructure.Persistence.Entities.DevelopmentAssignmentRecord row, CancellationToken token)
        {
            var lease = await inner.OpenAsync(row, token);
            return Interlocked.Increment(ref opened) == 1 ? new DrainLease(lease) : lease;
        }
    }
    private sealed class DrainLease(IWorkshopAuthoringLease inner) : IWorkshopAuthoringLease
    {
        public Task Completion => inner.Completion;
        public Task<string?> CompletionFeedbackAsync(CancellationToken token) => inner.CompletionFeedbackAsync(token);
        public Task<string?> ProgressFingerprintAsync(CancellationToken token) => inner.ProgressFingerprintAsync(token);
        public Task<WorkshopVerificationFeedback?> WaitForVerificationAsync(CancellationToken token) => inner.WaitForVerificationAsync(token);
        public async ValueTask DisposeAsync()
        {
            draining.TrySetResult(); await releaseDrain.Task;
            await inner.DisposeAsync();
        }
    }

    public static async Task RunAsync(WebApplication app, HttpClient http, string output, WorkshopExecutor executor,
        Backend backend, ControlledReadPermissions permissions, Func<WebApplication> rebuild, Func<WebApplication, long, Task> execute, string? playwrightModule, CancellationToken token)
    {
        var workspace = Path.Combine(output, "deployment-workspace");
        var scripts = Path.Combine(workspace, "scripts"); var children = new List<Process>();
        string Marker(string name) => Path.Combine(workspace, name);
        string Quote(string value) => "'" + value.Replace("'", "''") + "'";
        var fullStarted = Marker("full-started"); var fullRelease = Marker("full-release");
        Task? active = null, late = null, stopped = null;
        Task<IDisposable>? queuedAdmission = null;
        using var admissionCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var createdWork = new List<(string Path, long Id)>();
        var originalHostStopped = false;
        Task run(long id) => execute(app, id);
        try
        {
            var first = await Create("Запроси чтение справочника для проверки защиты выкладки.");
            active = run(first.Id);
            var access = await Until(async () => { var page = await Get(first.Path + "/access"); return page["items"]!.AsArray().Count > 0 ? page : null; });
            var admission = app.Services.GetRequiredService<IWorkshopDeploymentAdmission>();
            // Same Shared mode used by the host UI-only publisher, no actual assets are changed.
            using (await admission.EnterAsync(90001, Guid.NewGuid(), token))
            {
                var ui = Start("Shared", "[IO.File]::WriteAllText(" + Quote(Marker("ui-static")) + ", 'static fixture')");
                await Exit(ui); Check(File.Exists(Marker("ui-static")), "Static UI Shared publication remains available while authoring is active");
            }
            var full = Start("Exclusive", "[IO.File]::WriteAllText(" + Quote(fullStarted) + ", 'owned stop/publish marker'); " +
                "$until=[DateTime]::UtcNow.AddSeconds(180); while (!(Test-Path -LiteralPath " + Quote(fullRelease) + ")) { if ([DateTime]::UtcNow -gt $until) { throw 'Owned full gate timeout' }; Start-Sleep -Milliseconds 50 }");
            await WaitQueue(1);
            Check(!File.Exists(fullStarted) && permissions.Replies == 0, "Full update cannot stop the human-waiting workshop or answer its request");
            await executor.Tools!.CatalogAsync(token);
            var compiler = StartVerify("[IO.File]::WriteAllText(" + Quote(Marker("compiler-available")) + ", 'independent compiler marker')");
            await Exit(compiler);
            Check(File.Exists(Marker("compiler-available")) && !File.Exists(fullStarted), "Waiting full update holds no build lock: the active workshop can still verify");
            var lateAdmission = queuedAdmission = admission.EnterAsync(90002, Guid.NewGuid(), admissionCancellation.Token);
            await WaitQueue(2); Check(!lateAdmission.IsCompleted, "A newer Shared activity never bypasses the queued full update");
            await Post(first.Path + "/access/" + access["items"]![0]!["id"]!.GetValue<long>(), new { assignmentId = first.Id, decision = "once" });
            await draining.Task.WaitAsync(token);
            Check(!File.Exists(fullStarted), "Native reply/terminal result alone does not release protection before authoring drain");
            releaseDrain.TrySetResult(); await active.WaitAsync(token);
            await Until(() => Task.FromResult(File.Exists(fullStarted) ? new JsonObject() : null));
            Check(!lateAdmission.IsCompleted, "Full publication excludes new MCP activity");
            var sends = executor.Sends; var sessions = backend.Sessions.Count;
            var second = await Create("Обсудим задачу после обновления."); late = run(second.Id);
            var queued = await Until(async () => { var view = await Get(second.Path); return view["turns"]![0]!["execution"]!["error"]?.GetValue<string>()?.StartsWith("Ожидает допуска") == true ? view : null; });
            Check(queued["turns"]![0]!["execution"]!["status"]!.GetValue<string>() == "Queued" && executor.Sends == sends && backend.Sessions.Count == sessions,
                "Late work is durable Queued before native creation, not a lost prompt or an extra session");
            if (playwrightModule is not null)
            {
                Console.WriteLine("Checking deployment queue in visible Chrome: " + output);
                var browser = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { Path.GetFullPath("tests/PluginWorkshopSmoke/deployment-browser.mjs"), http.BaseAddress!.GetLeftPart(UriPartial.Authority), second.Path, output, playwrightModule }) browser.ArgumentList.Add(argument);
                using var process = Process.Start(browser)!;
                var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
                await process.WaitForExitAsync(token);
                var diagnostic = await stdout + await stderr;
                await File.WriteAllTextAsync(Path.Combine(output, "deployment-browser-output.txt"), diagnostic, token);
                Check(process.ExitCode == 0, "Visible Chrome deployment queue failed: " + diagnostic);
            }
            await File.WriteAllTextAsync(fullRelease, "release", token); await Exit(full);
            using (await lateAdmission.WaitAsync(token)) { } queuedAdmission = null;
            await late.WaitAsync(token);
            Check((await Get(second.Path))["turns"]![0]!["execution"]!["status"]!.GetValue<string>() == "Completed" && executor.Sends == sends + 1,
                "Exactly one original queued prompt resumes after publication; no fabricated user turn");

            // Stop while admission is pending must not create a native chat or leave an unknown-send fence.
            using (var held = File.Open(Path.Combine(workspace, "artifacts", "todograph-update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
            {
                sessions = backend.Sessions.Count; sends = executor.Sends;
                var stop = await Create("Обсудим отмену ожидания обновления."); stopped = run(stop.Id);
                await WaitQueue(1);
                var view = await Get(stop.Path); var execution = view["turns"]![0]!["execution"]!;
                await Post(stop.Path + "/control", new { requestId = Guid.NewGuid(), assignmentId = stop.Id, action = "stop", expectedRevision = execution["revision"]!.GetValue<int>() });
                await stopped.WaitAsync(token);
                Check((await Get(stop.Path))["turns"]![0]!["execution"]!["status"]!.GetValue<string>() == "Cancelled" && backend.Sessions.Count == sessions && executor.Sends == sends,
                    "Stop cancels the exact waiting ticket before native creation; it is not an unknown dispatch");
            }
            using (await admission.EnterAsync(90003, Guid.NewGuid(), token)) { }
            var failed = await Create("Симулируй техническое прерывание без отказа пользователя."); await run(failed.Id);
            Check((await Get(failed.Path))["turns"]![0]!["execution"]!["status"]!.GetValue<string>() == "Blocked", "Known drained failure keeps its terminal outcome");
            executor.FailInterrupt = true;
            var unknown = await Create("Симулируй техническое прерывание без отказа пользователя."); await run(unknown.Id);
            Check((await Get(unknown.Path))["turns"]![0]!["execution"]!["status"]!.GetValue<string>() == "Uncertain", "Unconfirmed native cleanup preserves the unknown fence");
            sends = executor.Sends; await run(unknown.Id);
            Check(executor.Sends == sends, "Deployment/recovery never replays an uncertain prompt"); executor.FailInterrupt = false;
            var unknownView = await Get(unknown.Path);
            await Post(unknown.Path + "/control", new { requestId = Guid.NewGuid(), assignmentId = unknown.Id, action = "stop", expectedRevision = unknownView["turns"]![0]!["execution"]!["revision"]!.GetValue<int>() });
            using (await admission.EnterAsync(90004, Guid.NewGuid(), token)) { }
            foreach (var script in new[] { "install-todograph-autostart.ps1", "remove-todograph-autostart.ps1" })
            {
                // Copies have no administrator helper/installed paths, so even a
                // regression cannot stop the real application from this fixture.
                var rejected = Start("Shared", "& " + Quote(Path.Combine(scripts, script)) + " -SessionId owned-rejected-shared");
                var stdout = rejected.StandardOutput.ReadToEndAsync(token); var stderr = rejected.StandardError.ReadToEndAsync(token);
                await rejected.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(25), token);
                var text = await stdout + await stderr;
                Check(rejected.ExitCode != 0 && text.Contains("requires Exclusive"), "Shared mode refuses host stop/install before elevation or side effects: " + text);
            }
            using (var held = File.Open(Path.Combine(workspace, "artifacts", "todograph-update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
            {
                var pending = await Create("Обсудим поручение после перезапуска host.");
                sends = executor.Sends; sessions = backend.Sessions.Count;
                var pendingRun = run(pending.Id); await WaitQueue(1);
                originalHostStopped = true; app.Lifetime.StopApplication(); await pendingRun.WaitAsync(token);
                await using (var scope = app.Services.CreateAsyncScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<TodoGraph.Infrastructure.Persistence.TodoGraphDbContext>();
                    var row = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.DevelopmentAssignments, item => item.Id == pending.Id, token);
                    Check(row.State == "Queued" && !row.ChatCreationStarted && !row.SubmissionStarted && row.ExecutorChatId is null && executor.Sends == sends && backend.Sessions.Count == sessions,
                        "Deployment shutdown preserves the exact unsubmitted queue entry, not Interrupted/Uncertain or a native create");
                }
                await using var restarted = rebuild(); await restarted.StartAsync(token);
                held.Dispose(); await execute(restarted, pending.Id);
                using var fresh = new HttpClient { BaseAddress = new Uri(restarted.Urls.Single()) };
                var recovered = await fresh.GetFromJsonAsync<JsonObject>(pending.Path, token);
                Check(recovered!["turns"]!.AsArray().Count == 1 && recovered["turns"]![0]!["execution"]!["id"]!.GetValue<long>() == pending.Id &&
                    recovered["turns"]![0]!["execution"]!["status"]!.GetValue<string>() == "Completed" && executor.Sends == sends + 1 && backend.Sessions.Count == sessions + 1,
                    "A new host runs the same queued assignment exactly once after publication, without a new user turn");
            }
            await WriteResult();
            Console.WriteLine("PASS workshop deployment admission: real driver/HTTP/SQLite and owned C#/PowerShell FIFO, user wait/explicit answer, independent build, terminal drain, writer fairness, queued prompt and Stop-before-create. " + output);
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(Path.Combine(output, "deployment-failure.txt"), error.ToString(), CancellationToken.None);
            throw;
        }
        finally
        {
            executor.FailInterrupt = false;
            releaseDrain.TrySetResult(); await File.WriteAllTextAsync(fullRelease, "release", CancellationToken.None);
            foreach (var child in children) { if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); } child.Dispose(); }
            admissionCancellation.Cancel();
            if (queuedAdmission is not null) { try { (await queuedAdmission).Dispose(); } catch (OperationCanceledException) { } }
            foreach (var work in createdWork)
            {
                if (originalHostStopped) break;
                var requestId = Guid.NewGuid();
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    var view = await Get(work.Path); var execution = view["turns"]![0]!["execution"]!;
                    if (execution["status"]!.GetValue<string>() is not ("Queued" or "Running" or "CreatingChat")) break;
                    using var reply = await http.PostAsJsonAsync(work.Path + "/control", new { requestId, assignmentId = work.Id, action = "stop", expectedRevision = execution["revision"]!.GetValue<int>() }, token);
                    if (reply.IsSuccessStatusCode) break;
                    var message = await reply.Content.ReadAsStringAsync(token);
                    if (reply.StatusCode != System.Net.HttpStatusCode.Conflict || !message.Contains("Поручение изменилось"))
                        throw new Exception("Owned cleanup failed: " + message);
                }
            }
            await Task.WhenAll(new[] { active, late, stopped }.OfType<Task>()).WaitAsync(TimeSpan.FromSeconds(30));
        }

        async Task WriteResult() => await File.WriteAllTextAsync(Path.Combine(output, "deployment-result.json"), JsonSerializer.Serialize(new
        { passed = true, controlledModel = true, realDriver = true, realHttpSqlite = true, realFifo = true, installed = false,
            limits = "Owned full-update commands write file markers only; no production host shutdown, plugin installation or user repository operations." }), token);
        async Task<(string Path, long Id)> Create(string text)
        {
            var created = await Post("/api/workshop/chats", new { requestId = Guid.NewGuid() });
            var path = $"/api/workshop/projects/{created["projectId"]!.GetValue<Guid>()}/chats/{created["id"]!.GetValue<Guid>()}";
            var view = await Post(path + "/messages", new { requestId = Guid.NewGuid(), text, model = "fixture/model", variant = (string?)null });
            var result = (path, view["turns"]![0]!["execution"]!["id"]!.GetValue<long>()); createdWork.Add(result); return result;
        }
        async Task<JsonObject> Get(string path) => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing HTTP view");
        async Task<JsonObject> Post(string path, object input)
        { using var response = await http.PostAsJsonAsync(path, input, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, path + ": " + text); return JsonNode.Parse(text)!.AsObject(); }
        async Task<JsonObject> Until(Func<Task<JsonObject?>> read)
        { var until = DateTimeOffset.UtcNow.AddSeconds(25); while (DateTimeOffset.UtcNow < until) { var value = await read(); if (value is not null) return value; await Task.Delay(50, token); } throw new TimeoutException("Owned deployment condition did not become ready"); }
        async Task WaitQueue(int count) => await Until(() => Task.FromResult(Directory.GetFiles(Path.Combine(workspace, "artifacts", "todograph-update.lock.queue"), "*.json").Length >= count ? new JsonObject() : null));
        Process Start(string mode, string command) => Spawn("invoke-update.ps1", command, mode);
        Process StartVerify(string command) => Spawn("invoke-verify.ps1", command, null);
        Process Spawn(string script, string command, string? mode)
        {
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var key in new[] { "BOY_SCOUT_VERIFY_SESSION", "BOY_SCOUT_UPDATE_SESSION", "BOY_SCOUT_UPDATE_MODE", "BOY_SCOUT_PLUGIN_UPDATE_SESSION", "BOY_SCOUT_PLUGIN_UPDATE_ID" }) start.Environment.Remove(key);
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(scripts, script), "-SessionId", "owned-deployment-" + Guid.NewGuid().ToString("N"), "-Command", command }) start.ArgumentList.Add(arg);
            if (mode is not null) { start.ArgumentList.Add("-Mode"); start.ArgumentList.Add(mode); }
            var process = Process.Start(start)!; children.Add(process); return process;
        }
        async Task Exit(Process process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(25), token);
            Check(process.ExitCode == 0, await stdout + await stderr);
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
