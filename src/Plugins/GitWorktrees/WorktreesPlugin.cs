using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace TodoGraph.GitWorktreesPlugin;

public sealed class WorktreesPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<RemovalQueueStore>();
        services.AddSingleton<CreationAdmission>(); services.AddSingleton<CreationUiAdmission>(); services.AddSingleton<CreationJobs>(); services.AddHostedService<CreationJobsWorker>();
        services.AddSingleton<ArchiveSettings>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ArchiveRetention>();
        services.AddScoped<ArchiveCommands>();
        services.AddSingleton<ArchiveAvailabilityReader>();
        services.AddScoped<ArchivedRemoval>();
        services.AddScoped<DirectoryUsers>();
        services.AddSingleton<GitLockAdmission>(); services.AddScoped<GitLockRepair>();
        services.AddScoped<ProcessStops>();
        services.AddScoped<RemovalRecovery>();
        services.AddScoped<WorktreeRemoval>();
        services.AddScoped<RemovalQueue>();
        services.AddScoped<WorktreeBackups>();
        services.AddSingleton<WorktreeBackupAdmission>();
        services.AddHostedService<RemovalQueueWorker>();
        services.AddSingleton<WorktreeCatalog>();
        services.AddSingleton<WorktreeSizeReader>();
        services.AddHostedService(provider => provider.GetRequiredService<WorktreeCatalog>());
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, WorktreeJsonContext.Default));
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/settings", ([FromServices] ArchiveSettings settings) => WorktreeJson.Result(settings.Read()));
        endpoints.MapPost("/projects/{projectId:guid}/worktree-archives", async (Guid projectId, [FromBody] CreateWorktreeArchive request, [FromServices] WorktreeBackups backups, CancellationToken token) =>
        { var job = await backups.Enqueue(projectId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", null, new JsonObject { ["requestId"] = job.Request.RequestId, ["state"] = job.State })); });
        endpoints.MapPut("/settings", async ([FromBody] SaveArchiveSettings request, [FromServices] ArchiveSettings settings, CancellationToken token) => WorktreeJson.Result(await settings.Save(request, token)));
        AiWorktreeCreation.Map(endpoints);
        CreationJobs.Map(endpoints);
        CreationUi.Map(endpoints);
        CreationRecovery.Map(endpoints);
        endpoints.MapGet("/projects/{projectId:guid}/catalog", async (Guid projectId, [FromServices] IPluginProjectContext projects, [FromServices] WorktreeCatalog catalog, CancellationToken token) => catalog.ObserveCatalog(projectId, await projects.RepositoryAsync(projectId, token)));
        endpoints.MapPost("/projects/{projectId:guid}/catalog/refresh", async (Guid projectId, [FromServices] IPluginProjectContext projects, [FromServices] WorktreeCatalog catalog, CancellationToken token) => catalog.ObserveCatalog(projectId, await projects.RepositoryAsync(projectId, token), true));
        endpoints.MapGet("/projects/{projectId:guid}/sizes", async (Guid projectId, [FromServices] IPluginProjectContext projects, [FromServices] WorktreeCatalog catalog, CancellationToken token) => catalog.ObserveSizes(projectId, await projects.RepositoryAsync(projectId, token)));
        endpoints.MapPost("/projects/{projectId:guid}/sizes/refresh", async (Guid projectId, string? directory, [FromServices] IPluginProjectContext projects, [FromServices] WorktreeCatalog catalog, CancellationToken token) =>
        {
            var repository = await projects.RepositoryAsync(projectId, token);
            return directory is null ? catalog.ObserveSizes(projectId, repository, true) : catalog.RefreshSize(projectId, repository, directory);
        });
        endpoints.MapGet("/projects/{projectId:guid}/background", (Guid projectId, [FromServices] WorktreeCatalog catalog) => catalog.Watches(projectId));
        endpoints.MapDelete("/projects/{projectId:guid}/background", (Guid projectId, string? part, [FromServices] WorktreeCatalog catalog) => { if (part is not (null or "catalog" or "sizes")) throw new ArgumentException("Неизвестный вид наблюдения."); catalog.ForgetWatch(projectId, part ?? "catalog"); return Results.Ok(); });
        endpoints.MapPost("/projects/{projectId:guid}/open-folder", async (Guid projectId, [FromBody] OpenCatalogFolder request, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeReader reader, CancellationToken token) =>
        {
            if (!OperatingSystem.IsWindows()) return Results.StatusCode(501);
            var status = await reader.ReadStatusAsync(await projects.RepositoryAsync(projectId, token), request.Directory, null, false, token);
            if (status.State != "Ready" || status.WorktreePath is null) return Results.Conflict(new JsonObject { ["error"] = status.Message ?? "Worktree недоступен." });
            token.ThrowIfCancellationRequested();
            var start = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false }; start.ArgumentList.Add(status.WorktreePath);
            using var process = System.Diagnostics.Process.Start(start); return WorktreeJson.Result(new JsonObject { ["started"] = process is not null });
        });
        endpoints.MapGet("/projects/{projectId:guid}/branches", async (Guid projectId, [FromServices] IPluginProjectContext projects, CancellationToken token) =>
        {
            var root = await projects.RepositoryAsync(projectId, token);
            var result = await PluginGit.Required(root, ["for-each-ref", "--format=%(refname)%00%(objectname)", "refs/heads/", "refs/remotes/"], token);
            return result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\0')).Where(parts => parts.Length == 2 && !parts[0].EndsWith("/HEAD", StringComparison.Ordinal))
                .Select(parts => new JsonObject { ["reference"] = parts[0], ["name"] = parts[0].StartsWith("refs/heads/") ? parts[0][11..] : parts[0][13..], ["commit"] = parts[1], ["local"] = parts[0].StartsWith("refs/heads/") }).ToArray();
        });
        endpoints.MapPost("/projects/{projectId:guid}/create", async (Guid projectId, [FromBody] Create request, [FromServices] IPluginProjectContext projects,
            [FromServices] IGitWorkspaceCreator creator, CancellationToken token) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(3)); token = deadline.Token;
            var root = PluginGit.Address(await projects.RepositoryAsync(projectId, token));
            if (request.Mode is not ("new" or "existing")) throw new ArgumentException("Выберите новую или существующую ветку.");
            var start = request.StartCommit;
            if (start is null || start.Length is not (40 or 64) || !start.All(char.IsAsciiHexDigit)) throw new ArgumentException("Обновите список баз и выберите полный SHA.");
            var common = PluginGit.Address(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token));
            using var lease = PluginGit.Lease(common); var data = PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N"));
            if (MutationJournal.Read(data, request.RequestId) is not null) return MutationJournal.Result(await CreationRecovery.Resolve(await MutationJournal.Execute(data, request.RequestId, request, _ => throw new InvalidOperationException(), token, WorktreeJson.Options), root, projectId, creator, token), WorktreeJson.Options);
            if (request.Mode == "new")
            {
                if (string.IsNullOrWhiteSpace(request.Branch) || request.Branch.StartsWith('-') || request.Branch.StartsWith("refs/") ||
                    (await PluginGit.Run(root, ["check-ref-format", "refs/heads/" + request.Branch], token)).Code != 0) throw new ArgumentException("Недопустимое имя новой ветки.");
                if ((await PluginGit.Run(root, ["show-ref", "--verify", "--quiet", "refs/heads/" + request.Branch], token)).Code == 0) throw new InvalidOperationException("Новая ветка уже существует; выберите режим существующей.");
                return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, async ct =>
                {
                    var receipt = await creator.CreateAsync(root, "todograph:repository:" + projectId.ToString("N"), new(request.RequestId, request.Branch, request.DirectoryName, start), ct);
                    if (receipt.State != "Completed") throw new InvalidOperationException(receipt.Message ?? "Создание не подтверждено.");
                    return new JsonObject { ["directory"] = receipt.WorktreePath, ["branch"] = receipt.Branch };
                }, token, WorktreeJson.Options), WorktreeJson.Options);
            }
            if (string.IsNullOrWhiteSpace(request.Branch) || request.Branch.StartsWith('-') || request.Branch.StartsWith("refs/") ||
                (await PluginGit.Run(root, ["check-ref-format", "refs/heads/" + request.Branch], token)).Code != 0) throw new ArgumentException("Недопустимое локальное имя ветки.");
            var actual = await PluginGit.Required(root, ["rev-parse", "--verify", "refs/heads/" + request.Branch], token);
            if (!actual.Equals(start, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Ветка изменилась. Обновите список баз.");
            var name = request.DirectoryName;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name != name.Trim() || name.EndsWith('.') || name is "." or ".." || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
                System.Text.RegularExpressions.Regex.IsMatch(name, "^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) throw new ArgumentException("Укажите безопасное имя папки, не путь.");
            var destination = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-worktrees", name);
            PluginGit.DemandPlain(destination);
            if (File.Exists(destination) || Directory.Exists(destination)) throw new InvalidOperationException("Папка уже существует; не перезаписывается.");
            var inventory = await PluginGit.Required(root, ["worktree", "list", "--porcelain", "-z"], token);
            var fields = inventory.Split('\0');
            if (fields.Contains("branch refs/heads/" + request.Branch)) throw new InvalidOperationException("Ветка уже занята в другом worktree.");
            if (fields.Where(x => x.StartsWith("worktree ")).Any(x => PluginGit.Same(x[9..], destination) || destination.StartsWith(PluginGit.Address(x[9..]) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                throw new InvalidOperationException("Путь занят или вложен в существующую копию.");
            var config = await PluginGit.Required(root, ["config", "--local", "--list"], token);
            return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, async ct =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!); PluginGit.DemandPlain(destination);
                await PluginGit.Required(root, ["-c", "core.hooksPath=/dev/null", "-c", "submodule.recurse=false", "worktree", "add", "--no-guess-remote", "--", destination, request.Branch], ct);
                if (await PluginGit.Required(destination, ["symbolic-ref", "--short", "HEAD"], ct) != request.Branch || await PluginGit.Required(destination, ["rev-parse", "HEAD"], ct) != actual ||
                    config != await PluginGit.Required(root, ["config", "--local", "--list"], ct)) throw new InvalidOperationException("Создание или сохранность tracking не подтверждены.");
                return new JsonObject { ["directory"] = destination, ["branch"] = request.Branch };
            }, token, WorktreeJson.Options), WorktreeJson.Options);
        });
        endpoints.MapGet("/projects/{projectId:guid}/receipts/{requestId:guid}", async (Guid projectId, Guid requestId, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorkspaceCreator creator, CancellationToken token) =>
        {
            var root = await projects.RepositoryAsync(projectId, token);
            var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            if (MutationJournal.Read(PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N")), requestId) is { } receipt) return WorktreeJson.Result(await CreationRecovery.Resolve(receipt, root, projectId, creator, token));
            var created = await creator.ReadAsync(root, "todograph:repository:" + projectId.ToString("N"), requestId, token);
            return created is null ? Results.NotFound() : WorktreeJson.Result(new PluginReceipt(requestId, created.State == "Completed" ? "Completed" : "Unknown", created.Message, new JsonObject { ["directory"] = created.WorktreePath, ["branch"] = created.Branch }));
        });
        endpoints.MapGet("/projects/{projectId:guid}/removal-queue", async (Guid projectId, [FromServices] RemovalQueueStore store, [FromServices] ArchiveAvailabilityReader reader, CancellationToken token) =>
        {
            var snapshot = store.Read();
            var availability = await reader.Read(snapshot.Where(job => job.ProjectId == projectId).ToArray(), token);
            return new JsonObject { ["items"] = WorktreeJson.Node(store.View(projectId, snapshot, availability)) };
        });
        foreach (var action in new[] { "restore", "restore-branch", "delete" })
        {
            var command = action;
            endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{removalId:guid}/archives/{archiveId:guid}/" + action,
                async (Guid projectId, Guid removalId, Guid archiveId, [FromBody] ArchiveActionRequest request, [FromServices] ArchiveCommands archives, CancellationToken token) =>
                WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Действие с архивом поставлено в очередь, не подтверждение выполнения.",
                    WorktreeJson.Node(await archives.Enqueue(projectId, removalId, archiveId, command, request.RequestId, token, request.DeleteCurrentVersion)))));
        }
        endpoints.MapGet("/projects/{projectId:guid}/removal-queue/{requestId:guid}/directory-users", async (Guid projectId, Guid requestId, [FromServices] DirectoryUsers users, CancellationToken token) =>
            WorktreeJson.Result(await users.Read(projectId, requestId, token)));
        endpoints.MapGet("/projects/{projectId:guid}/removal-queue/{requestId:guid}/git-lock", async (Guid projectId, Guid requestId, [FromServices] GitLockRepair repair, CancellationToken token) =>
            WorktreeJson.Result(await repair.Read(projectId, requestId, token)));
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/git-lock/clear", async (Guid projectId, Guid requestId, [FromBody] ClearGitLock request, [FromServices] GitLockRepair repair, CancellationToken token) =>
            MutationJournal.Result(await repair.Clear(projectId, requestId, request, token), WorktreeJson.Options));
        endpoints.MapGet("/projects/{projectId:guid}/removal-queue/{requestId:guid}/git-lock/receipts/{commandId:guid}", async Task<IResult> (Guid projectId, Guid requestId, Guid commandId, [FromServices] GitLockRepair repair, CancellationToken token) =>
            await repair.Receipt(projectId, requestId, commandId, token) is { } receipt ? WorktreeJson.Result(receipt) : Results.NotFound());
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/process-stops", async (Guid projectId, Guid requestId, [FromBody] RequestProcessStop request, [FromServices] ProcessStops stops, CancellationToken token) =>
            WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Сохранён запрос разрешения, не остановка процесса.", WorktreeJson.Node(ProcessStops.View(await stops.Request(projectId, requestId, request, token))))));
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/process-stops/{stopId:guid}/decision", async (Guid projectId, Guid requestId, Guid stopId, [FromBody] RemovalDecision request, [FromServices] ProcessStops stops, CancellationToken token) =>
        { await stops.Reply(projectId, requestId, stopId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Ответ принят AInbox. Это не подтверждение остановки.", new JsonObject { ["stopId"] = stopId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/process-stops/{stopId:guid}/cancel", async (Guid projectId, Guid requestId, Guid stopId, [FromBody] CancelRemoval request, [FromServices] ProcessStops stops, CancellationToken token) =>
        { if (request.RequestId == Guid.Empty) throw new ArgumentException("RequestId обязателен."); await stops.Cancel(projectId, requestId, stopId, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Дальнейшая остановка отменена; прежнее закрытие не отзывается.", new JsonObject { ["stopId"] = stopId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/process-stops/{stopId:guid}/resume", async (Guid projectId, Guid requestId, Guid stopId, [FromBody] CancelRemoval request, [FromServices] ProcessStops stops, CancellationToken token) =>
        { if (request.RequestId == Guid.Empty) throw new ArgumentException("RequestId обязателен."); await stops.Resume(projectId, requestId, stopId, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Проверка возобновлена. Остановка требует адресного согласия.", new JsonObject { ["stopId"] = stopId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/archives/{archiveId:guid}/cleanup/decision", async (Guid projectId, Guid requestId, Guid archiveId, [FromBody] RemovalDecision request, [FromServices] ArchiveRetention retention, CancellationToken token) =>
        { await retention.Reply(projectId, requestId, archiveId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Решение по архиву принято AInbox, не подтверждение удаления.", new JsonObject { ["archiveId"] = archiveId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/archives/{archiveId:guid}/cleanup/cancel", async (Guid projectId, Guid requestId, Guid archiveId, [FromBody] CancelRecovery request, [FromServices] ArchiveRetention retention, CancellationToken token) =>
        { await retention.Cancel(projectId, requestId, archiveId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Очистка выбранного ZIP отменена.", new JsonObject { ["archiveId"] = archiveId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/archives/{archiveId:guid}/cleanup/resume", async (Guid projectId, Guid requestId, Guid archiveId, [FromBody] CancelRecovery request, [FromServices] ArchiveRetention retention, CancellationToken token) =>
        { await retention.Resume(projectId, requestId, archiveId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Очистка ZIP возобновлена с повторной проверкой.", new JsonObject { ["archiveId"] = archiveId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/recovery", async (Guid projectId, Guid requestId, [FromBody] CancelRemoval request, [FromServices] RemovalRecovery recovery, CancellationToken token) =>
        { await recovery.Check(projectId, requestId, request.RequestId, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Системная проверка сохранена. Удаление пока не запускается.", new JsonObject { ["requestId"] = requestId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/recovery/decision", async (Guid projectId, Guid requestId, [FromBody] RemovalDecision request, [FromServices] RemovalRecovery recovery, CancellationToken token) =>
        { await recovery.Reply(projectId, requestId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Адресное решение принято AInbox. Результат продолжения — в исходном удалении.", new JsonObject { ["requestId"] = requestId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/recovery/permanent", async (Guid projectId, Guid requestId, [FromBody] CancelRecovery request, [FromServices] RemovalRecovery recovery, CancellationToken token) =>
        { await recovery.PreparePermanent(projectId, requestId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", null, new JsonObject { ["requestId"] = requestId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/recovery/choices", async (Guid projectId, Guid requestId, [FromBody] CancelRecovery request, [FromServices] RemovalRecovery recovery, CancellationToken token) =>
        { await recovery.PrepareChoices(projectId, requestId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", null, new JsonObject { ["requestId"] = requestId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/recovery/cancel", async (Guid projectId, Guid requestId, [FromBody] CancelRecovery request, [FromServices] RemovalRecovery recovery, CancellationToken token) =>
        { await recovery.Cancel(projectId, requestId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Продолжение отменено. Уже удалённые файлы не возвращаются.", new JsonObject { ["requestId"] = requestId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/decision", async (Guid projectId, Guid requestId, [FromBody] RemovalDecision request, [FromServices] ArchivedRemoval archived, CancellationToken token) =>
        { await archived.Reply(projectId, requestId, request, token); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Ответ принят AInbox; результат удаления проверяйте в исходной операции.", new JsonObject { ["requestId"] = requestId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/resume", async (Guid projectId, Guid requestId, [FromBody] ResumeArchivedRemoval request, [FromServices] ArchivedRemoval archived, CancellationToken token) =>
        { if (request.RequestId == Guid.Empty) throw new ArgumentException("RequestId обязателен."); await archived.Resume(projectId, requestId, token, request.CleanupFailedAttempts, request.DeleteBranch); return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", null, new JsonObject { ["requestId"] = requestId })); });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue", async (Guid projectId, [FromBody] Remove request, [FromServices] RemovalQueue queue, CancellationToken token) =>
        {
            var job = await queue.Enqueue(projectId, request, token);
            return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Добавлено в очередь. Это подтверждение постановки, не удаления worktree.", new JsonObject { ["requestId"] = job.Request.RequestId, ["state"] = job.State }));
        });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/cancel", async (Guid projectId, Guid requestId, [FromBody] CancelRemoval request, [FromServices] RemovalQueue queue, CancellationToken token) =>
        {
            if (request.RequestId == Guid.Empty) throw new ArgumentException("RequestId обязателен.");
            var job = await queue.Cancel(projectId, requestId, token);
            return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", null, new JsonObject { ["requestId"] = job.Request.RequestId, ["state"] = job.State }));
        });
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/retry", async (Guid projectId, Guid requestId, [FromBody] CancelRemoval request, [FromServices] ArchivedRemoval archived, CancellationToken token) =>
        {
            var job = await archived.RetryPermanent(projectId, requestId, request.RequestId, token);
            return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", "Повтор исходного удаления добавлен в очередь, не подтверждение удаления.", new JsonObject { ["requestId"] = job.Request.RequestId, ["state"] = job.State }));
        });
        endpoints.MapPost("/projects/{projectId:guid}/remove", async (Guid projectId, [FromBody] Remove request, [FromServices] WorktreeRemoval removal, CancellationToken token) =>
            MutationJournal.Result(await removal.ExecuteAsync(projectId, request, token), WorktreeJson.Options));
        endpoints.MapPost("/projects/{projectId:guid}/removal-queue/{requestId:guid}/acknowledge", async (Guid projectId, Guid requestId, [FromBody] CancelRemoval request, [FromServices] RemovalQueue queue, CancellationToken token) =>
        {
            if (request.RequestId == Guid.Empty) throw new ArgumentException("RequestId обязателен.");
            var job = await queue.Acknowledge(projectId, requestId, token);
            return WorktreeJson.Result(new PluginReceipt(request.RequestId, "Completed", null, new JsonObject { ["requestId"] = job.Request.RequestId, ["state"] = job.State }));
        });
    }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record Create(Guid RequestId, string Mode, string Branch, string DirectoryName, string StartCommit);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record Remove(Guid RequestId, string Directory, string? ExpectedHead, string? ExpectedBranch,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IncludeIgnored = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CleanupMissing = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ArchiveUnavailable = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Permanent = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] Guid? Replaces = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ArchiveWorktree = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CleanupFailedAttempts = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DeleteBranch = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ArchiveOnly = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] IReadOnlyList<BackupArchiveReference>? ReplaceArchives = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record CancelRemoval(Guid RequestId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record OpenCatalogFolder(string Directory);
