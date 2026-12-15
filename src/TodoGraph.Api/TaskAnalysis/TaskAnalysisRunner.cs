using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using TodoGraph.Api.Materials;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.TaskAnalysis;

public sealed class TaskAnalysisRunner(IServiceScopeFactory scopes, MaterialSnapshotStore store,
    IChatSessions chats, ITaskAnalysisAgent agent, ILogger<TaskAnalysisRunner> logger, TaskAnalysisCumulative? cumulative = null, TaskAnalysisRangeRunner? ranges = null,
    TaskAnalysisNavigationRunner? navigation = null, TaskAnalysisPolicy? policy = null)
{
    public async Task ProcessAsync(long id, CancellationToken hostToken)
    {
        var owner = Guid.NewGuid().ToString("N");
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (await db.TaskAnalyses.Where(row => row.Id == id && row.ActiveTaskId != null && row.LeaseUntil <= now)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, owner).SetProperty(row => row.LeaseUntil, now + 60000), hostToken) != 1) return;
        }
        using var owned = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        var heartbeat = KeepAliveAsync(id, owner, owned);
        try { await ProcessOwnedAsync(id, owner, owned.Token); }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            logger.LogWarning(error, "Task analysis {AnalysisId} stopped without changing its task.", id);
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await db.TaskAnalyses.Where(row => row.Id == id && row.LeaseOwner == owner && row.LeaseUntil > now && row.ActiveTaskId != null)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Failed").SetProperty(row => row.Error,
                        error is OperationCanceledException ? "Ожидание анализатора прервано; исходная задача не изменена." : error.Message)
                    .SetProperty(row => row.CompletedAt, DateTimeOffset.UtcNow).SetProperty(row => row.ActiveTaskId, (Guid?)null), hostToken);
        }
        finally
        {
            owned.Cancel(); await heartbeat;
            // Release with a fresh token even on graceful host shutdown. The stored phase/chat/message remain resumable.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.TaskAnalyses.Where(row => row.Id == id && row.LeaseOwner == owner)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, (string?)null).SetProperty(row => row.LeaseUntil, 0L), cleanup.Token);
        }
    }

    private async Task ProcessOwnedAsync(long id, string owner, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.TaskAnalyses.SingleAsync(item => item.Id == id, token);
        if (row.Mode != TaskAnalysisNavigationMaterials.Mode && policy?.NavigationEnabled == true)
            throw new InvalidOperationException("Прежний сплошной анализ доступен только как архив. Запустите новый адресный разбор истории.");
        if (row.Status == "Queued")
        {
            row.SnapshotId = Guid.NewGuid(); row.StartedAt = DateTimeOffset.UtcNow; row.Status = "Capturing";
            await db.SaveChangesAsync(token); // Reserve the exact capture before any filesystem side effect.
        }
        if (row.Status == "Capturing")
        {
            var snapshot = await store.GetAsync(row.ProjectId, row.TaskId, row.SnapshotId!.Value, token);
            if (snapshot is null)
            {
                var data = await scope.ServiceProvider.GetRequiredService<TaskMaterialsReader>().ReadAsync(row.ProjectId, row.TaskId, false, token)
                    ?? throw new InvalidOperationException("Задача анализа больше не существует.");
                if (data.CurrentRunId != row.RunId) throw new InvalidOperationException("Запуск задачи изменился до фиксации материалов. Нужен новый анализ.");
                await store.SaveAsync(new(row.SnapshotId.Value, row.ProjectId, row.TaskId, row.RunId, "forensic", "queued",
                    DateTimeOffset.UtcNow, null, false, [], []), token);
                return; // The existing material worker collects evidence; this is not an analysis result.
            }
            if (snapshot.Status is "queued" or "collecting") return;
            if (snapshot.Status is not ("complete" or "partial")) throw new InvalidOperationException("Не удалось собрать материалы анализа: " + snapshot.Status);
            var evidence = await TaskAnalysisEvidence.CollectAsync(store, snapshot, row.Id, token);
            var bytes = await store.ReadFileAsync(snapshot, "todograph.json", token) ?? throw new InvalidDataException("Нет истории задачи.");
            using var dataJson = JsonDocument.Parse(bytes);
            var run = await db.ProcessRuns.AsNoTracking().SingleAsync(item => item.Id == row.RunId && item.ProjectTaskId == row.TaskId, token);
            var process = await scope.ServiceProvider.GetRequiredService<ProcessCatalogHandler>().GetAsync(run.ProcessId, token)
                ?? throw new InvalidOperationException("Настройка модели процесса отсутствует.");
            if (string.IsNullOrWhiteSpace(process.OpenCodeModel)) throw new InvalidOperationException("Сначала настройте модель процесса для анализатора.");
            var profile = new ProcessDto(process.Id, process.Name, false, process.OpenCodeModel, process.OpenCodeVariant, null, []);
            var directory = dataJson.RootElement.GetProperty("project").GetProperty("fullPath").GetString()
                ?? throw new InvalidDataException("В снимке отсутствует каталог проекта.");
            var gaps = evidence.Gaps.ToList();
            if (await db.TaskSupplements.AsNoTracking().AnyAsync(item => item.TaskId == row.TaskId, token))
                gaps.Add(new("task-supplements", "missing", "Существующий materials-контракт не включает дополнения и чаты их координатора (BSR-000306). Полнота истории не подтверждена."));
            if (snapshot.RunId != row.RunId) gaps.Add(new("task", "changed", "Задача перешла на другой запуск во время сбора материалов."));
            var capturedAt = dataJson.RootElement.GetProperty("asOf").GetDateTimeOffset();
            var capturedRun = dataJson.RootElement.GetProperty("runs").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == row.RunId);
            var interim = capturedRun.GetProperty("status").GetString() != "Completed";
            row.InputJson = JsonSerializer.Serialize(new TaskAnalysisInput(profile, directory, capturedAt, interim, gaps.ToArray())
                { Comment = row.Comment }, TaskAnalysisEvidence.Json);
            db.TaskAnalysisFiles.AddRange(evidence.Files);
            row.Status = "ChatQueued";
            await db.SaveChangesAsync(token); // Atomic frozen input and file aliases, before model work.
        }
        var input = JsonSerializer.Deserialize<TaskAnalysisInput>(row.InputJson ?? throw new InvalidDataException("Нет закреплённого контекста анализа."), TaskAnalysisEvidence.Json)
            ?? throw new InvalidDataException("Некорректный контекст анализа.");
        if (row.Status == "CreatingChat") throw new InvalidOperationException("Исход создания чата неизвестен. Повторное создание автоматически запрещено; запрос сохранён.");
        if (row.Status == "ChatQueued")
        {
            row.StartedAt ??= DateTimeOffset.UtcNow;
            row.Status = "CreatingChat"; await db.SaveChangesAsync(token);
            var chat = await chats.CreateAsync(new($"Анализ задачи · {row.TaskId:N} · #{row.Id}", input.Directory, null), token);
            row.ChatId = chat.ChatId; row.Status = "Analyzing"; await db.SaveChangesAsync(token);
        }
        if (row.Mode == TaskAnalysisNavigationMaterials.Mode && row.Status is "Analyzing" or "Pausing")
        {
            await (navigation ?? throw new InvalidOperationException("Навигационный анализатор не зарегистрирован.")).ProcessAsync(id, owner, token);
            return;
        }
        if (row.Cumulative && row.Status is "Analyzing" or "Pausing")
        {
            if (row.ExecutionVersion == 2)
                await (ranges ?? throw new InvalidOperationException("Range executor не зарегистрирован.")).ProcessAsync(id, owner, token);
            else await (cumulative ?? throw new InvalidOperationException("Накопительный анализатор не зарегистрирован.")).ProcessAsync(id, owner, token);
            return;
        }
        if (row.Status != "Analyzing" || row.ChatId is null) throw new InvalidOperationException("Некорректная фаза анализатора.");
        if (row.Source == "Manual")
            input = input with { Images = await db.AgentContextImages.AsNoTracking().Where(file => file.TaskAnalysisId == id)
                .OrderBy(file => file.Position).Select(file => new OpenCodeImageInput(file.FileName, file.ContentType, file.Content)).ToArrayAsync(token) };
        using var tools = new TaskAnalysisTools(scopes, store, row.Id, owner);
        var report = await agent.AnalyzeAsync(row.Id, row.ChatId.Value, input, tools, token);
        if (string.IsNullOrWhiteSpace(report) || report.Length > 100000) throw new InvalidOperationException("Анализатор вернул пустой или чрезмерно большой отчёт (максимум 100000 символов).");
        var files = await db.TaskAnalysisFiles.AsNoTracking().Where(item => item.AnalysisId == row.Id).ToArrayAsync(token);
        var partial = files.Length == 0 || files.Any(file => file.ReviewStatus != "Reviewed") ||
            input.Gaps.Any(gap => gap.Status is not ("not-collected" or "available" or "archived-evidence"));
        row.Report = (row.ContinuationOfId is { } previous ? $"> Продолжение анализа #{previous} на прежнем снимке; новые события задачи не собирались.\n\n" : "") +
            $"> Системная граница: {(input.IsInterim ? "промежуточный" : "итоговый")} анализ на {input.CapturedAt:O}. " +
            $"{(partial ? "Разбор частичный" : "Разобран заявленный набор доступных текстовых материалов")}. " +
            $"По отметкам анализатора разобрано {files.Count(file => file.ReviewStatus == "Reviewed")} из {files.Length} файлов. " +
            "Gaps и подтверждения чтения/разбора доступны отдельно; это не приёмка задачи или изменений.\n\n" + report.Trim();
        row.Status = partial ? "Partial" : "Completed";
        row.CompletedAt = DateTimeOffset.UtcNow; row.ActiveTaskId = null;
        await db.SaveChangesAsync(token);
    }

    private async Task KeepAliveAsync(long id, string owner, CancellationTokenSource lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), lifetime.Token);
                await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (await db.TaskAnalyses.Where(row => row.Id == id && row.LeaseOwner == owner && row.LeaseUntil > now && row.ActiveTaskId != null)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseUntil, now + 60000), lifetime.Token) != 1)
                { lifetime.Cancel(); return; }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { logger.LogWarning(error, "Task analysis {AnalysisId} lost its lease.", id); lifetime.Cancel(); }
    }
}

public sealed class TaskAnalysisWorker(IServiceScopeFactory scopes, TaskAnalysisRunner runner, ILogger<TaskAnalysisWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Task analyst worker will retry saved requests."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public async Task ProcessPendingAsync(CancellationToken token)
    {
        long[] pending;
        await using (var scope = scopes.CreateAsyncScope())
            pending = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.AsNoTracking()
                .Where(row => row.ActiveTaskId != null).OrderBy(row => row.Id).Select(row => row.Id).Take(20).ToArrayAsync(token);
        foreach (var id in pending) await runner.ProcessAsync(id, token);
    }
}
