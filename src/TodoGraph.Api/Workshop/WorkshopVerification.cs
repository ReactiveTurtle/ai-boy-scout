using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Inbox;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed record WorkshopCheck(string Name, bool Passed);
public sealed record WorkshopVerificationReport(Guid RequestId, string Key, string Plugin, string Revision, string Status,
    string Message, IReadOnlyList<WorkshopCheck> Checks, IReadOnlyList<string> Limits, string Diagnostics, long? InboxRequestId = null)
{
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public string? SetupMessage { get; init; }
    public bool CanCloseSetup { get; init; }
}

/// <summary>Source snapshot/data only. Never evaluates project files or loads a plugin assembly.</summary>
public sealed record WorkshopPackageSnapshot(string Revision, IReadOnlyDictionary<string, byte[]> Files)
{
    public static async Task<WorkshopPackageSnapshot> CaptureAsync(WorkshopSourcePlugin plugin, CancellationToken token)
    {
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal); long size = 0; var entries = 0;
        await Visit(plugin.Directory);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, bytes) in files) { digest.AppendData(Encoding.UTF8.GetBytes(path + "\0" + Convert.ToHexString(SHA256.HashData(bytes)) + "\n")); }
        return new(Convert.ToHexString(digest.GetHashAndReset()), files);

        async Task Visit(string directory)
        {
            PluginGit.DemandPlain(directory);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 4096) throw new InvalidOperationException("Snapshot превышает 4096 элементов.");
                if (new[] { "bin", "obj", "node_modules", ".git", ".opencode" }.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)) continue;
                var relative = Path.GetRelativePath(plugin.Directory, path).Replace('\\', '/');
                _ = WorkshopFileTools.PathFor(plugin, relative);
                if (Directory.Exists(path)) { await Visit(path); continue; }
                if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidOperationException("Snapshot: файл больше 1 МиБ: " + relative);
                var bytes = await File.ReadAllBytesAsync(path, token); size += bytes.Length;
                if (bytes.Length > 1024 * 1024 || size > 16 * 1024 * 1024) throw new InvalidOperationException("Snapshot превышает 16 МиБ.");
                files.Add(relative, bytes);
            }
        }
    }
}

public sealed class WorkshopVerification(string platform, IInboxTextRequests? inbox, string? nativeSession, bool withinVerificationFixture = false)
{
    public const string HostWaitGuide = "plugin_verify is HOST-MANAGED: after source/rules admission and a durable receipt it may return state=Pending with a Queued/Running check. Pending is progress, NOT an error, completion or blocker. Do not poll tools/model, sleep, create a new UUID, ask the user to continue, or mutate source while that check runs. Return outcome Continue; the host waits for the real verification or addressed AInbox decision without another paid prompt, then resumes this SAME assignment with exact receipt IDs. Replay of that requestId/key returns the active or saved result, never a new check. Only one active check per assignment, at most 32 check IDs. Actual Failed diagnostics require fixes/recheck; actual Blocked/Unknown/user cancellation stops without a new report-only prompt. Host Stop/restart fences and original owner/snapshot/permissions remain authoritative; an old unknown operation is not automatically rerun. On recovery reread owner_rules; resume only the exact known addressed Waiting request when the host explicitly identifies it. This grants no shell, installation, permission replies, arbitrary runtime fixture or real project Verify/rebase.";
    public const string Guide = "plugin_verify compiles supported UI/backend source for packages declaring plugin dependencies, but never loads those dependencies or runs their runtime/startup/HTTP scenarios. Such a result is deliberately Blocked with passed compilation checks and an explicit runtime limitation, NOT Passed or plugin readiness. Inspect source diagnostics first: correct compiler errors and recheck in the SAME assignment without asking the user to continue. Once supported compilation succeeds, a missing runtime fixture is a concrete capability blocker; report exact dependencies and unverified paths, do not remove dependencies or required behavior to manufacture PASS. This compile-only boundary is not fixed by an AInbox setup approval. Genuine missing environment tools still use the original addressed setup request. An unknown AInbox publication preserves its exact ExternalId; never create a new request/check UUID to bypass uncertain delivery. Existing completed/unknown/interrupted requests are not automatically replayed.";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string Journal(TodoGraphDbContext db, Guid chat, Guid request)
        => Path.Combine(DataRoot(db), "workshop-file-receipts", chat.ToString("N"), request.ToString("N"));
    internal static string DataRoot(TodoGraphDbContext db)
    {
        // The configured host DB data root may intentionally be relocated via a
        // junction. Resolve ONLY that root, never plugin input or journal children.
        // The canonical target and all remaining descendants still fail closed on
        // reparse points; the shared source guard is deliberately unchanged.
        var data = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(db.Database.GetDbConnection().DataSource))!);
        var root = data.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? data.FullName;
        PluginGit.DemandPlain(root);
        return root;
    }
    public static IReadOnlyList<WorkshopVerificationReport> Reports(string journal)
    {
        var directory = Path.Combine(journal, "checks");
        if (!Directory.Exists(directory)) return [];
        var reports = new List<WorkshopVerificationReport>();
        foreach (var file in Directory.GetFiles(directory, "*-view.json").Order(StringComparer.Ordinal))
        {
            try
            {
                using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                var report = JsonSerializer.Deserialize<WorkshopVerificationReport>(reader.ReadToEnd(), Json) ?? throw new IOException("Пустой отчёт проверки.");
                if (report.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(report.Key) || string.IsNullOrWhiteSpace(report.Plugin) || report.Revision is null || report.Message is null ||
                    report.Checks is null || report.Limits is null || report.Diagnostics is null || report.Status is not ("Queued" or "Running" or "Passed" or "Failed" or "Publishing" or "Waiting" or "Blocked" or "Cancelled" or "Deferred" or "Interrupted" or "Unknown"))
                    throw new JsonException("Неполный отчёт проверки.");
                reports.Add(report.Status == "Queued" && File.Exists(Path.Combine(directory, report.RequestId.ToString("N"), "package", "running.marker"))
                    ? report with { Status = "Running", Message = "Выполняется ограниченная проверка снимка." } : report);
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                Guid.TryParseExact(Path.GetFileName(file).Split('-')[0], "N", out var id);
                reports.Add(new(id, "", "Проверка плагина", "", "Unknown", "Не удалось прочитать отчёт проверки. Переписка сохранена; восстановите доступ к исходному отчёту, не повторяйте неизвестное исполнение.", [], [], error.Message));
            }
        }
        return reports.OrderBy(report => report.StartedAt).ThenBy(report => report.RequestId).ToArray();
    }
    internal static async Task Save(string journal, WorkshopVerificationReport report, CancellationToken token)
    {
        var directory = Path.Combine(journal, "checks"); Directory.CreateDirectory(directory); PluginGit.DemandPlain(directory);
        var path = Path.Combine(directory, report.RequestId.ToString("N") + "-view.json"); var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(report, Json), token); File.Move(temporary, path, true);
    }
    public async Task<WorkshopVerificationReport> RunAsync(Guid id, WorkshopSourcePlugin plugin, WorkshopPackageSnapshot snapshot,
        string journal, Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        var work = Path.Combine(journal, "checks", id.ToString("N")); var source = Path.Combine(work, "source"); var output = Path.Combine(work, "package");
        var previous = Reports(journal).SingleOrDefault(item => item.RequestId == id);
        var resumeWaiting = previous?.Status == "Waiting";
        if (resumeWaiting && (previous!.Revision != snapshot.Revision || previous.Key != plugin.Key)) throw new InvalidOperationException("Снимок ожидающей проверки изменился. Согласие не перенесено на новые исходники.");
        var report = resumeWaiting ? previous! : new WorkshopVerificationReport(id, plugin.Key, plugin.Name, snapshot.Revision, "Queued", "Ожидает очереди проверок.", [], [], "");
        Directory.CreateDirectory(source); Directory.CreateDirectory(output); PluginGit.DemandPlain(work);
        foreach (var (relative, bytes) in snapshot.Files)
        {
            var path = Path.Combine(source, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, bytes, token);
        }
        await Save(journal, report, token);
        var container = "tg-workshop-" + Guid.NewGuid().ToString("N");
        var resumed = false;
        try
        {
            if (resumeWaiting && !await AwaitSetup()) return report;
            while (true)
            {
                await demandCurrent(token);
                var previousResult = Path.Combine(output, "verification.json");
                if (File.Exists(previousResult)) File.Move(previousResult, Path.Combine(output, "verification.previous.json"), true);
                var authorityNonce = Guid.NewGuid().ToString("N");
                string Quote(string value) => "'" + value.Replace("'", "''") + "'";
                var script = Path.Combine(platform, "scripts", "verify-workshop-package.ps1"); PluginGit.DemandPlain(script);
                var command = "& " + Quote(script) + " -Snapshot " + Quote(source) + " -Output " + Quote(output) +
                    " -Contracts " + Quote(typeof(ModuleContracts.Plugins.ITodoGraphPlugin).Assembly.Location) +
                    " -Support " + Quote(typeof(PluginGit).Assembly.Location) + " -OriginalSource " + Quote(plugin.Directory) + " -Container " + Quote(container) +
                    " -OwnerPid " + Environment.ProcessId + " -OwnerStartedTicks " + Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks + " -AuthorityNonce " + Quote(authorityNonce);
                var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
                var start = new ProcessStartInfo(shell) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, CreateNoWindow = true, WorkingDirectory = platform };
                foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(platform, "scripts", "invoke-verify.ps1"), "-SessionId", "workshop-" + id.ToString("N"), "-Command", command }) start.ArgumentList.Add(argument);
                if (withinVerificationFixture)
                {
                    // Explicit owned-fixture seam only; production never derives this
                    // decision from an inherited environment variable.
                    var session = Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION") ?? throw new InvalidOperationException("Fixture must run inside invoke-verify.");
                    var lockPath = Path.Combine(platform, "artifacts", "build-test.lock");
                    JsonNode metadata;
                    using (var lockReader = new StreamReader(new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                        metadata = JsonNode.Parse(await lockReader.ReadToEndAsync(token))!;
                    if (metadata["sessionId"]?.GetValue<string>() != session) throw new InvalidOperationException("Fixture does not own the verification lock.");
                    try
                    {
                        using var probe = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                        throw new InvalidOperationException("Fixture verification lock is not held; stale metadata is not ownership.");
                    }
                    catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33) { }
                    start.ArgumentList.Clear();
                    foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", command }) start.ArgumentList.Add(argument);
                    start.Environment["BOY_SCOUT_VERIFY_SESSION"] = session;
                }
                // A child must always take the normal queue, including when its parent was
                // launched by the updater. Never inherit a flag that bypasses the lock.
                if (!withinVerificationFixture) start.Environment.Remove("BOY_SCOUT_VERIFY_SESSION");
                var diagnostics = new StringBuilder(); var logGate = new object(); var diagnosticsTruncated = false;
                using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить host-проверку.");
                async Task Drain(StreamReader reader)
                {
                    var buffer = new char[2048]; int count;
                    while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
                    {
                        lock (logGate) { diagnostics.Append(buffer, 0, count); if (diagnostics.Length > 16000) { diagnostics.Remove(0, diagnostics.Length - 16000); diagnosticsTruncated = true; } }
                    }
                }
                var stdout = Drain(process.StandardOutput); var stderr = Drain(process.StandardError);
                async Task AuthorizeStages()
                {
                    string? grantedPhase = null;
                    try
                    {
                        while (!process.HasExited)
                        {
                            var requestFile = Path.Combine(output, "authority.request.json");
                            if (File.Exists(requestFile))
                            {
                                JsonNode? request = null;
                                try
                                {
                                    using var reader = new StreamReader(new FileStream(requestFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                                    request = JsonNode.Parse(await reader.ReadToEndAsync(token));
                                }
                                catch (FileNotFoundException) { /* The previous phase consumed its request. */ }
                                catch (UnauthorizedAccessException) { /* Windows can report delete-pending as access denied; never grant without a readable request. */ }
                                var phase = request?["phase"]?.GetValue<string>();
                                if (request?["nonce"]?.GetValue<string>() == authorityNonce && phase != grantedPhase && Guid.TryParseExact(phase, "N", out _))
                                {
                                    // Queue admission is not execution authority: recheck the
                                    // assignment, caller policy/location and source owner AFTER
                                    // the lock and before each compiler/container phase.
                                    await demandCurrent(token);
                                    var permit = Path.Combine(output, "authority.permit.json");
                                    await File.WriteAllTextAsync(permit + ".tmp", request!.ToJsonString(), token); File.Move(permit + ".tmp", permit, true);
                                    grantedPhase = phase;
                                }
                            }
                            await Task.Delay(100, token);
                        }
                    }
                    catch { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } throw; }
                }
                try { await Task.WhenAll(process.WaitForExitAsync(token), stdout, stderr, AuthorizeStages()); }
                catch { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } try { await Task.WhenAll(stdout, stderr); } catch (OperationCanceledException) { } throw; }
                await demandCurrent(token);
                var resultFile = Path.Combine(output, "verification.json");
                string DiagnosticText() => (diagnosticsTruncated ? "Журнал ограничен: показаны последние 16000 символов; более ранний вывод не сохранён.\n" : "") + diagnostics;
                if (!File.Exists(resultFile)) throw new IOException("Host-проверка не оставила подтверждённого результата. " + DiagnosticText());
                var result = JsonNode.Parse(await File.ReadAllTextAsync(resultFile, token))!;
                var status = result["status"]!.GetValue<string>(); var message = result["message"]!.GetValue<string>();
                var partial = status == "Partial";
                report = report with { Status = partial ? "Blocked" : status, Message = status switch
                    {
                        "Partial" => "Частичная проверка: поддержанная сборка выполнена. " + message + " Нужен отдельный поддерживаемый стенд verifier; настройка или согласие в AInbox не добавляют эту возможность. Исходники и результаты сборки сохранены, готовность плагина не подтверждена.",
                        "Passed" => "Доступные проверки этого снимка пройдены. Плагин не установлен и не включён; полная UI/E2E-проверка этим не подтверждается.",
                        "Failed" => "Проверка снимка не пройдена. " + message,
                        "Blocked" => "Для проверки нужна настройка зависимости или отдельный поддерживаемый путь. " + message,
                        _ => message
                    },
                    Checks = result["checks"]!.Deserialize<WorkshopCheck[]>(Json)!.Select(check => check with { Name = check.Name switch
                    {
                        "UI bundle" => "Сборка интерфейса",
                        "Backend compile (no project execution)" => "Компиляция серверной части без project hooks",
                        "Docker: ABI, startup, declared HTTP assertions" => "Изолированный запуск и HTTP-проверки",
                        "Docker: isolated-v1 private host, HTTP, worker drain, six collected generations" => "Приватный host, HTTP, завершение workers и 6 выгруженных поколений",
                        "Canonical public API declaration data preflight" => "Проверка декларации публичного API каноническим parser (только данные)",
                         "Docker: guarded public-read-json-v1 SDK integration with declarative synthetic contract fixture (not real provider/business E2E)" => "Публичный read SDK: декларативная JSON contract fixture (не реальный provider/E2E)",
                         "Docker: assignment-guard-v1 host proxy, both phases, ownership/disabled/misaddress, retained tasks/errors and six collected generations" => "assignment-guard-v1: host proxy, обе фазы, ownership/disabled/адресация и 6 выгруженных поколений (не реальный workflow)",
                        _ => check.Name
                    } }).ToArray(),
                    Limits = result["limits"]!.Deserialize<string[]>(Json)!.Select(limit => limit switch
                    {
                        "No project hooks, dependency installation or host execution of plugin code." => "Без выполнения project hooks, установки зависимостей и исполнения кода плагина на host.",
                         "UI is compiled, not browser-tested. Declare backend HTTP assertions in workshop.checks.json; unrelated user scenarios remain unverified." => "Интерфейс проверен компилятором, не браузером. HTTP-проверки покрывают только объявления workshop.checks.json; остальные пользовательские сценарии не проверены.",
                         "Assignment guard profile uses declared synthetic requests only; no business storage setup, real session submission, Git/rebase or native process scenario is verified. HTTP behavior is checked only when requests are declared." => "Профиль guard проверяет только объявленные синтетические запросы: без подготовки business-хранилища, реальных сессий, Git/rebase и native-процессов. HTTP-поведение проверяется только при наличии requests.",
                        _ => limit
                    }).ToArray(), Diagnostics = DiagnosticText() };
                if (partial)
                {
                    report = report with { Limits = [.. report.Limits, "Runtime зависимостей или экспортируемых capabilities, запуск и HTTP assertions не выполнялись. Частичная сборка не является PASS, установкой или разрешением на запуск."] };
                    await Save(journal, report, token); return report;
                }
                if (report.Status == "Blocked" && result["capabilityBlocked"]?.GetValue<bool>() == true)
                {
                    report = report with { Message = report.Message + " Нужен отдельно поддержанный профиль verifier; согласие или настройка в AInbox не добавляют отсутствующую capability. Новый запрос настройки не создавался." };
                    await Save(journal, report, token); return report;
                }
                if (process.ExitCode != 0 && report.Status == "Passed") report = report with { Status = "Failed", Message = "Процесс проверки завершился с ошибкой; PASS не подтверждён." };
                if (report.Status != "Blocked") { await Save(journal, report, token); return report; }
                if (resumed)
                {
                    report = report with { Message = report.Message + " После ответа условия всё ещё не выполнены; повторный запрос того же согласия не создавался." };
                    await Save(journal, report, token); return report;
                }
                if (!await AwaitSetup()) return report;
                // Only a known finished, blocked check is retried; an interrupted/unknown
                // process leaves the mutation journal fenced and is never replayed here.
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            report = report with { Status = "Interrupted", Message = "Проверка остановлена. Снимок и исходное поручение сохранены; автоматического повтора нет." };
            await Save(journal, report, CancellationToken.None);
            if (report.InboxRequestId is { } requestId && inbox is not null)
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await inbox.CancelAsync(requestId, cancel.Token); }
                catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException) { System.Diagnostics.Trace.TraceError("Workshop setup request cancellation not confirmed: {0}", error.Message); }
            }
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await Save(journal, report with { Status = "Unknown", Message = "Исход проверки не подтверждён: " + error.Message + ". Не повторяйте её под новым ID без сверки." }, CancellationToken.None);
            throw;
        }
        finally
        {
            // Killing the Docker CLI does not necessarily stop its container. Address only
            // this invocation's random name, never enumerate/stop unrelated containers.
            var engineFile = Path.Combine(output, "engine.json");
            if (File.Exists(engineFile))
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    var engine = JsonNode.Parse(await File.ReadAllTextAsync(engineFile, cleanup.Token))!;
                    var endpoint = engine["endpoint"]!.GetValue<string>();
                    if (engine["container"]?.GetValue<string>() != container || !System.Text.RegularExpressions.Regex.IsMatch(endpoint, @"^npipe:/{2,4}\./pipe/[^\r\n]+$"))
                        throw new IOException("Метаданные собственного контейнера изменены; чужой ресурс не остановлен.");
                    var start = new ProcessStartInfo("docker") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                    start.Environment["DOCKER_HOST"] = endpoint; start.Environment.Remove("DOCKER_CONTEXT");
                    foreach (var arg in new[] { "rm", "-f", container }) start.ArgumentList.Add(arg);
                    using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(cleanup.Token); var stderr = process.StandardError.ReadToEndAsync(cleanup.Token);
                    try { await process.WaitForExitAsync(cleanup.Token); await Task.WhenAll(stdout, stderr); }
                    catch { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } throw; }
                    if (process.ExitCode != 0 && !(await stderr).Contains("No such container", StringComparison.OrdinalIgnoreCase)) throw new IOException(await stderr);
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or OperationCanceledException or JsonException)
                {
                    var message = "Остановка/уборка собственного контейнера " + container + " не подтверждена. Восстановите локальный Docker и сверьте именно этот ресурс; не повторяйте проверку под новым ID. Метаданные: " + engineFile + ". " + error.Message;
                    await Save(journal, report with { Status = "Unknown", Message = message }, CancellationToken.None);
                    throw new IOException(message, error);
                }
            }
        }
        async Task<bool> AwaitSetup()
        {
            await demandCurrent(token);
            report = report with { SetupMessage = report.SetupMessage ?? $"Проверка плагина «{plugin.Name}» ({plugin.Id}), проект «{plugin.OwnerName}» ({plugin.ProjectId}), снимок {snapshot.Revision[..12]} остановлена. {report.Message}\nНастройте указанную зависимость и подтвердите «Продолжить». Это лишь повторная проверка условий, не установка, включение плагина или выдача широких прав. Если host-возможность отсутствует, требуется отдельная доработка. Можно отложить или отменить проверку; исходники сохранятся." };
            if (inbox is null)
            {
                report = report with { Status = "Blocked", Message = report.Message + " Запрос не доставлен: AInbox не подключён. Подключите сервис и восстановите исходную проверку." };
                await Save(journal, report, token); return false;
            }
            InboxTextRequest request;
            try
            {
                if (report.InboxRequestId is null)
                {
                    report = report with { Status = "Publishing", Message = "Публикуем адресный запрос настройки в AInbox. До сохранения обращения ответ недоступен." };
                    await Save(journal, report, token);
                }
                request = report.InboxRequestId is { } existing
                    ? await ReadOriginalRequest(existing)
                    : await inbox.PublishAsync(new("workshop-check-" + id.ToString("N"), "Мастерская: требуется настройка проверки",
                        report.SetupMessage!, nativeSession), token);
            }
            catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                var knownDenied = error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound };
                report = report with { Status = knownDenied && report.InboxRequestId is null ? "Blocked" : "Unknown", Message = "Доставка/восстановление запроса AInbox не подтверждены: " + error.Message + ". Исходный ExternalId: workshop-check-" + id.ToString("N") + ". Не ожидаем ответ на неподтверждённое обращение. Восстановите подключение и сверьте этот ID в AInbox; не создавайте новый запрос или проверку под другим ID." };
                await Save(journal, report, token); return false;
            }
            if (request.ExternalId != "workshop-check-" + id.ToString("N")) throw new IOException("Ответ AInbox относится к другому исходному запросу; он не применён.");
            report = report with { Status = "Waiting", InboxRequestId = request.Id, Message = "Обращение AInbox сохранено. Ожидаем вашего решения по настройке проверки; исходники и черновик сохранены." }; await Save(journal, report, token);
            while (request.Status == "pending")
            {
                await Task.Delay(1500, token); await demandCurrent(token);
                request = await ReadOriginalRequest(request.Id);
            }
            var reply = request.Reply?.Text.Trim();
            if (request.Status is "cancelled" or "rejected")
            {
                report = report with { Status = reply == "Отложить" ? "Deferred" : "Cancelled", Message = "Исходный запрос настройки закрыт без продолжения. Проверка не возобновлена, исходники сохранены." };
                await Save(journal, report, token); return false;
            }
            if (!string.Equals(reply, "Продолжить", StringComparison.OrdinalIgnoreCase))
            {
                await inbox.CancelAsync(request.Id, token);
                report = report with { Status = string.Equals(reply, "Отмена", StringComparison.OrdinalIgnoreCase) ? "Cancelled" : "Deferred", Message = "Проверка отложена/отменена ответом пользователя; исходники сохранены. Повторный запрос в этом поручении не создаётся." }; await Save(journal, report, token); return false;
            }
            if (request.Status != "applied") await inbox.ResolveAsync(request.Id, "applied", "Повторно проверяем условия; согласие не создаёт отсутствующую возможность.", token);
            resumed = true;
            var marker = Path.Combine(output, "running.marker"); if (File.Exists(marker)) File.Delete(marker);
            report = report with { Status = "Queued", Message = "Повторная проверка условий после ответа пользователя.", InboxRequestId = request.Id }; await Save(journal, report, token);
            return true;
        }
        async Task<InboxTextRequest> ReadOriginalRequest(long requestId)
        {
            var expected = "workshop-check-" + id.ToString("N");
            var request = await inbox!.GetAsync(requestId, token) ?? throw new IOException("Исходный запрос настройки отсутствует. Новое обращение и автоматический повтор не создавались.");
            if (request.ExternalId != expected) throw new IOException("AInbox ID связан с другим исходным обращением. Чужой ответ не применён.");
            return request;
        }
    }
}
