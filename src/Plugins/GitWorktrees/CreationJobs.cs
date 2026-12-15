using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

internal sealed record CreationJob(Guid ProjectId, string CallerId, string Repository, CreateWithAi Input, string Digest, DateTimeOffset CreatedAt,
    string State = "Queued", PluginReceipt? Receipt = null, string? Message = null, Guid? CancelRequestId = null);
internal sealed record CreationJobView(Guid RequestId, string State, PluginReceipt? Receipt, string? Message, int? Position);
internal sealed record CancelCreationJob(Guid RequestId);
internal class CreationAdmission : IDisposable
{
    private readonly SemaphoreSlim slot = new(1, 1);
    internal IDisposable? TryEnter() => slot.Wait(0) ? new Lease(slot) : null;
    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable { private SemaphoreSlim? current = semaphore; public void Dispose() => Interlocked.Exchange(ref current, null)?.Release(); }
    public void Dispose() => slot.Dispose();
}
internal sealed class CreationUiAdmission : CreationAdmission { }

// Owner-wide bounded durable queue, not detached work or a second Git creator.
internal sealed class CreationJobs
{
    private readonly string root;
    private string FileName => Path.Combine(root, "jobs.json");
    private readonly object activeSync = new();
    private Guid? active;
    private CancellationTokenSource? activeCancellation;
    public CreationJobs(IConfiguration configuration)
    {
        root = Path.Combine(configuration["Plugins:DataDirectory"] ?? throw new InvalidOperationException("Не настроен каталог данных плагинов."), "git-worktrees", "creation-jobs");
        PluginGit.DemandPlain(root); Directory.CreateDirectory(root);
    }
    internal FileStream WorkerLease() { var path = Path.Combine(root, "worker.lock"); PluginGit.DemandPlain(path); return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
    internal T Read<T>(Func<List<CreationJob>, T> read) => Locked(() => read(Load()));
    internal T Change<T>(Func<List<CreationJob>, T> change) => Locked(() =>
    {
        var jobs = Load(); var result = change(jobs); var bytes = JsonSerializer.SerializeToUtf8Bytes(jobs, WorktreeJsonContext.Default.ListCreationJob);
        if (bytes.Length > 4 * 1024 * 1024) throw new IOException("Очередь создания больше 4 МиБ; прежнее состояние сохранено.");
        var temporary = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); } File.Move(temporary, FileName, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); } return result;
    });
    private List<CreationJob> Load()
    {
        PluginGit.DemandPlain(FileName); if (!File.Exists(FileName)) return [];
        using var stream = File.OpenRead(FileName); if (stream.Length > 4 * 1024 * 1024) throw new IOException("Данные создания больше 4 МиБ.");
        var rows = JsonSerializer.Deserialize(stream, WorktreeJsonContext.Default.ListCreationJob) ?? throw new IOException("Данные создания повреждены.");
        if (rows.Count > 128 || rows.Any(row => row is null || row.Input is null || row.ProjectId == Guid.Empty || row.Input.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(row.CallerId)) || rows.Select(row => row.Input.RequestId).Distinct().Count() != rows.Count) throw new IOException("Данные создания повреждены; очередь не очищалась.");
        return rows;
    }
    private T Locked<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, (OperatingSystem.IsWindows() ? @"Global\" : "") + "TodoGraph.WorktreeCreation." + PluginGit.Digest(OperatingSystem.IsWindows() ? FileName.ToUpperInvariant() : FileName)); var acquired = false;
        try { try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(3)); } catch (AbandonedMutexException) { acquired = true; } if (!acquired) throw new IOException("Очередь создания занята; проверьте исходный запрос."); PluginGit.DemandPlain(root); return action(); }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
    internal CreationJobView View(Guid project, Guid id) => Read(jobs =>
    {
        var row = jobs.SingleOrDefault(row => row.ProjectId == project && row.Input.RequestId == id) ?? throw new KeyNotFoundException();
        return new CreationJobView(id, row.State, row.Receipt, row.Message, row.State == "Queued" ? jobs.Where(job => job.State == "Queued").TakeWhile(job => job.Input.RequestId != id).Count() + 1 : null);
    });
    internal void Set(Guid id, string state, PluginReceipt? receipt = null, string? message = null) => Change(jobs =>
    { var index = jobs.FindIndex(row => row.Input.RequestId == id); jobs[index] = jobs[index] with { State = state, Receipt = receipt, Message = message }; return true; });
    internal void Activate(Guid id, CancellationTokenSource cancellation) { lock (activeSync) { active = id; activeCancellation = cancellation; } }
    internal void Deactivate() { lock (activeSync) { active = null; activeCancellation = null; } }
    internal void Cancel(Guid project, Guid id, string caller, Guid cancelId)
    {
        Change(jobs => { var index = jobs.FindIndex(row => row.ProjectId == project && row.Input.RequestId == id); if (index < 0) throw new KeyNotFoundException(); var row = jobs[index]; if (row.CallerId != caller) throw new UnauthorizedAccessException("Отмена доступна только исходному инициатору.");
            if (jobs.Any(job => job.Input.RequestId != id && job.CancelRequestId == cancelId) || row.CancelRequestId is { } previous && previous != cancelId) throw new InvalidOperationException("Отмена уже имеет исходный RequestId. Проверьте прежний запрос.");
            if (row.State == "Queued") jobs[index] = row with { State = "Canceled", CancelRequestId = cancelId, Message = "Отменено до запуска ИИ и Git." };
            else if (row.State == "Running") jobs[index] = row with { State = "CancelRequested", CancelRequestId = cancelId, Message = "Останавливаем исходное создание; Git-исход проверяется отдельно." }; return true; });
        lock (activeSync) { if (active == id) activeCancellation?.Cancel(); }
    }
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/projects/{projectId:guid}/creation-jobs");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException or IOException or JsonException)
            {
                var message = error is IOException or JsonException ? "Не удалось прочитать или сохранить очередь создания. Прежние данные сохранены; проверьте исходный RequestId." : error.Message;
                return Results.Json(new System.Text.Json.Nodes.JsonObject { ["error"] = message }, WorktreeJson.Options, statusCode: error is UnauthorizedAccessException ? 403 : error is KeyNotFoundException ? 404 : error is IOException ? 503 : error is ArgumentException or JsonException ? 400 : 409);
            }
        });
        group.MapPost("", async (Guid projectId, HttpContext http, [FromBody] CreateWithAi input,
            [FromServices] CreationJobs jobs, [FromServices] IPluginProjectContext projects, CancellationToken token) =>
        {
            var context = http.Features.Get<PluginPublicCommandContext>() ?? throw new UnauthorizedAccessException("Нужен адресный вызов установленного плагина по явному действию пользователя.");
            if (context.RequestId != input.RequestId || input.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(input.Description) || input.Description.Length > 8000 || string.IsNullOrWhiteSpace(input.Model) || input.Model.Length > 250 || input.Variant?.Length > 100) throw new ArgumentException("Некорректное создание worktree.");
            var repository = PluginGit.Address(await projects.RepositoryAsync(projectId, token)); PluginGit.DemandPlain(repository); var digest = PluginGit.Digest(JsonSerializer.Serialize(input, WorktreeJson.Options));
            jobs.Change(rows =>
            {
                if (rows.SingleOrDefault(row => row.Input.RequestId == input.RequestId) is { } existing)
                { if (existing.ProjectId != projectId || existing.CallerId != context.CallerId || existing.Digest != digest || !PluginGit.Same(existing.Repository, repository)) throw new InvalidOperationException("RequestId уже связан с другим созданием."); return true; }
                if (rows.Count >= 128 || rows.Count(row => row.State == "Queued") >= 16) throw new InvalidOperationException("Очередь создания заполнена (1 активное + 16 ожидающих, 128 сохранённых операций). История не удалялась.");
                if (input.PreviousRequestId is { } previous && !rows.Any(row => row.Input.RequestId == previous && row.ProjectId == projectId && row.CallerId == context.CallerId && row.State == "Completed" && row.Input.Model == input.Model && row.Input.Variant == input.Variant)) throw new InvalidOperationException("Исходное уточнение этого инициатора не найдено или модель изменилась.");
                rows.Add(new(projectId, context.CallerId, repository, input, digest, DateTimeOffset.UtcNow)); return true;
            }); return WorktreeJson.Result(jobs.View(projectId, input.RequestId));
        });
        group.MapGet("/{requestId:guid}", async (Guid projectId, Guid requestId, [FromServices] CreationJobs jobs, [FromServices] CreationAdmission admission, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorkspaceCreator creator, CancellationToken token) =>
        {
            var view = jobs.View(projectId, requestId);
            if (view.State != "Unknown") return WorktreeJson.Result(view);
            using var slot = admission.TryEnter(); if (slot is null) return WorktreeJson.Result(view);
            var job = jobs.Read(rows => rows.Single(row => row.ProjectId == projectId && row.Input.RequestId == requestId));
            var root = await projects.RepositoryAsync(projectId, token); if (!PluginGit.Same(root, job.Repository)) return WorktreeJson.Result(view);
            var receipt = await CreationRecovery.Resolve(view.Receipt ?? new PluginReceipt(requestId, "Unknown", view.Message), root, projectId, creator, token);
            return WorktreeJson.Result(receipt.State == "Completed" ? view with { State = "Completed", Receipt = receipt, Message = receipt.Message } : view);
        });
        group.MapPost("/{originalId:guid}/cancel", (Guid projectId, Guid originalId, HttpContext http, [FromBody] CancelCreationJob input, [FromServices] CreationJobs jobs) =>
        { var context = http.Features.Get<PluginPublicCommandContext>(); if (context?.RequestId != input.RequestId) throw new UnauthorizedAccessException(); jobs.Cancel(projectId, originalId, context.CallerId, input.RequestId); return WorktreeJson.Result(jobs.View(projectId, originalId)); });
    }
}

internal sealed class CreationJobsWorker(CreationJobs jobs, IServiceScopeFactory scopes, ILogger<CreationJobsWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            FileStream? worker = null; try { worker = jobs.WorkerLease(); } catch (IOException) { }
            if (worker is not null) using (worker)
            {
                try
                {
                    foreach (var row in jobs.Read(rows => rows.Where(row => row.State is "Running" or "CancelRequested").ToArray())) await Resolve(row, stoppingToken);
                    while (!stoppingToken.IsCancellationRequested) { await Next(stoppingToken); await Task.Delay(500, stoppingToken); }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception) { logger.LogWarning("Очередь создания worktree недоступна; исходные запросы не повторялись."); }
            }
            try { await Task.Delay(1000, stoppingToken); } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
    private async Task Guard(CreationJob row, IServiceProvider services, CancellationToken token)
    {
        var ownership = services.GetRequiredService<IPluginProjectScope>(); var availability = services.GetRequiredService<IPluginProjectAvailability>(); var disabled = await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(row.ProjectId, token);
        foreach (var id in new[] { "git-worktrees", row.CallerId })
            if (!ownership.Allows(id, row.ProjectId) || disabled.Contains(id) || !await availability.EnabledAsync(id, row.ProjectId, token)) throw new UnauthorizedAccessException("Владелец или инициатор создания отключён/недоступен для проекта.");
        if (!PluginGit.Same(await services.GetRequiredService<IPluginProjectContext>().RepositoryAsync(row.ProjectId, token), row.Repository)) throw new InvalidOperationException("Репозиторий проекта изменился; создание остановлено.");
    }
    private async Task Next(CancellationToken token)
    {
        var next = jobs.Read(rows => rows.FirstOrDefault(row => row.State == "Queued")); if (next is null) return;
        await using var scope = scopes.CreateAsyncScope();
        using var admission = scope.ServiceProvider.GetRequiredService<CreationAdmission>().TryEnter(); if (admission is null) return;
        try { await Guard(next, scope.ServiceProvider, token); }
        catch (Exception error) when (error is UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException) { jobs.Set(next.Input.RequestId, "Failed", message: "Создание не запускалось: владелец, инициатор или репозиторий недоступны. Проверьте плагины/проект."); return; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token); jobs.Activate(next.Input.RequestId, cancellation);
        try
        {
            var claimed = jobs.Change(rows => { var index = rows.FindIndex(row => row.Input.RequestId == next.Input.RequestId && row.State == "Queued"); if (index < 0) return false; rows[index] = rows[index] with { State = "Running" }; return true; }); if (!claimed) return;
            var result = await AiWorktreeCreation.Execute(next.ProjectId, next.Input, scope.ServiceProvider.GetRequiredService<IPluginProjectContext>(), scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>(),
                scope.ServiceProvider.GetRequiredService<IPluginWorktreePlanningAgent>(), scope.ServiceProvider.GetRequiredService<IGitWorkspaceCreator>(), cancellation.Token, ct => Guard(next, scope.ServiceProvider, ct));
            jobs.Set(next.Input.RequestId, result.State == "Completed" ? "Completed" : "Unknown", result, result.Message);
        }
        catch (Exception) { await Resolve(next, CancellationToken.None); }
        finally { jobs.Deactivate(); }
    }
    private async Task Resolve(CreationJob row, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(10)); token = deadline.Token;
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            await Guard(row, scope.ServiceProvider, token); var common = await PluginGit.Required(row.Repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            var receipt = MutationJournal.Read(PluginGit.DataDirectory(common, "git-worktrees/" + row.ProjectId.ToString("N")), row.Input.RequestId);
            if (receipt is not null) receipt = await CreationRecovery.Resolve(receipt, row.Repository, row.ProjectId, scope.ServiceProvider.GetRequiredService<IGitWorkspaceCreator>(), token);
            jobs.Set(row.Input.RequestId, receipt?.State == "Completed" ? "Completed" : "Unknown", receipt, receipt?.Message ?? "Исход прерванного создания не подтверждён. Новый Git/ИИ запрос не запускался; проверьте исходный RequestId у владельца.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { jobs.Set(row.Input.RequestId, "Unknown", message: "Проверка исхода прервана. Исходный RequestId сохранён; создание автоматически не повторяется."); }
        catch (Exception) { jobs.Set(row.Input.RequestId, "Unknown", message: "Не удалось подтвердить исход создания. Данные сохранены; новый запрос автоматически не запускается."); }
    }
}
