using System.Text;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using TodoGraph.Api.OpenCode;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed class TaskAnalysisPolicy
{
    public bool NavigationEnabled { get; set; } = true;
    public bool CumulativeEnabled { get; set; } = true;
    public int PassLimit { get; set; } = 100;
    public int MinuteLimit { get; set; } = 30;
    public int ProjectionVersion { get; set; } = 3;
}

/// <summary>One durable packet per worker visit, allowing other analyses to make progress between packets.</summary>
public sealed class TaskAnalysisCumulative(IServiceScopeFactory scopes, IChatSessions chats,
    TaskAnalysisProjection projection, TaskAnalysisPacketAgent agent)
{
    private const int PacketCharacters = 12000;
    private static readonly JsonSerializerOptions PacketJson = new(TaskAnalysisEvidence.Json)
        { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public async Task ProcessAsync(long id, string owner, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await OwnedAsync(db, id, owner, token);
        var input = JsonSerializer.Deserialize<TaskAnalysisInput>(row.InputJson!, TaskAnalysisEvidence.Json)!;
        try
        {
            var pass = await db.TaskAnalysisPasses.Where(x => x.AnalysisId == id && x.Status != "Completed").OrderBy(x => x.Id).FirstOrDefaultAsync(token);
            if (row.PauseRequested || row.Status == "Pausing")
            {
                if (pass is not null && ActiveChat(pass) is { } child) await InterruptAsync(child, token);
                if (pass is not null)
                {
                    if (pass.OutputRepairState == "Running")
                    { pass.OutputRepairState = "Failed"; pass.OutputRepairError = "Уплотнение прервано пользователем. Исходный ответ сохранён; автоматическая попытка не повторяется."; }
                    pass.Status = "Interrupted"; pass.Attempt++;
                }
                Pause(row, row.ControlAction == "pause" ? "Анализ приостановлен пользователем." : row.PauseReason ?? "Анализ приостановлен.");
                await db.SaveChangesAsync(token); return;
            }
            if (!row.CumulativeInitialized)
            {
                if (input.PreviousPass is { } previous)
                {
                    for (var offset = 0; offset < previous.Report.Length;)
                    {
                        var end = Math.Min(previous.Report.Length, offset + 6000);
                        if (end < previous.Report.Length && char.IsHighSurrogate(previous.Report[end - 1])) end--;
                        db.TaskAnalysisPasses.Add(new() { AnalysisId = id, Kind = "Historical", Status = "Completed", CreatedAt = DateTimeOffset.UtcNow,
                            CompletedAt = DateTimeOffset.UtcNow, SourcesJson = JsonSerializer.Serialize(new { previous.AnalysisId, reportOffset = offset, reportEnd = end }, TaskAnalysisEvidence.Json),
                            Conclusion = "Фрагмент прежнего отчёта (исторические данные, не независимое подтверждение):\n" + previous.Report[offset..end] });
                        offset = end;
                    }
                }
                foreach (var file in await db.TaskAnalysisFiles.Where(x => x.AnalysisId == id && x.ReviewNote != null).OrderBy(x => x.FileId).ToArrayAsync(token))
                {
                    db.TaskAnalysisPasses.Add(new() { AnalysisId = id, Kind = "Historical", Status = "Completed", CreatedAt = DateTimeOffset.UtcNow,
                        CompletedAt = DateTimeOffset.UtcNow, SourcesJson = JsonSerializer.Serialize(new { file.FileId, file.SnapshotId, file.Path, file.Sha256, file.ReviewStatus }, TaskAnalysisEvidence.Json),
                        Conclusion = "Прежнее заключение о файле (исторические данные, не новая проверка):\n" + file.ReviewNote });
                    if (row.ProjectionVersion == 1 && file.ReviewStatus == "Reviewed")
                    {
                        var (text, hash) = await projection.ReadAsync(row, file, token);
                        await projection.VerifyCompletionAsync(row, file, token);
                        file.ProjectionCharacters = text.Length; file.ProjectionSha256 = hash; file.AnalysisThrough = text.Length;
                    }
                }
                // Preserve ALL previous entry conclusions as historical data, not new independent evidence.
                foreach (var note in await db.TaskAnalysisEntries.AsNoTracking().Where(x => x.AnalysisId == id && x.ReviewNote != null).OrderBy(x => x.FileId).ThenBy(x => x.Section).ThenBy(x => x.Index).ToArrayAsync(token))
                    db.TaskAnalysisPasses.Add(new() { AnalysisId = id, Kind = "Historical", Status = "Completed", CreatedAt = DateTimeOffset.UtcNow,
                        CompletedAt = DateTimeOffset.UtcNow, SourcesJson = JsonSerializer.Serialize(new { note.FileId, note.SourcePointer, note.RepresentationSha256 }, TaskAnalysisEvidence.Json),
                        Conclusion = "Историческое заключение прежнего прохода (данные, не повторное подтверждение):\n" + note.ReviewNote });
                row.CumulativeInitialized = true; row.BudgetStartedAt ??= DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(token);
            }
            if (pass is null)
            {
                var files = await db.TaskAnalysisFiles.Where(x => x.AnalysisId == id).OrderBy(x => x.FileId).ToArrayAsync(token);
                if (row.ProjectionVersion >= 3)
                {
                    await projection.PrepareSharedAsync(row, files, token);
                    await db.SaveChangesAsync(token);
                }
                else if (row.ProjectionVersion >= 2 && files.Any(file => file.ProjectionCharacters == null))
                {
                    foreach (var file in files.Where(file => file.ProjectionCharacters == null))
                    {
                        var (text, hash) = await projection.ReadAsync(row, file, token);
                        file.ProjectionCharacters = text.Length; file.ProjectionSha256 = hash;
                    }
                    row.Revision++; await db.SaveChangesAsync(token);
                }
                var slices = new List<TaskAnalysisSlice>(); var evidence = new List<object>(); var remaining = PacketCharacters;
                TaskAnalysisSharedContext[] sharedContext = [];
                var pendingFiles = files.Where(x => x.ProjectionCharacters == null || x.AnalysisThrough < x.ProjectionCharacters);
                if (row.ProjectionVersion >= 3)
                {
                    var shared = await TaskAnalysisSharedPackets.ReadAsync(db, projection, row, files, token);
                    slices.AddRange(shared.Slices); evidence.AddRange(shared.Evidence); sharedContext = shared.SharedContext;
                    pendingFiles = [];
                }
                if (row.ProjectionVersion >= 2) pendingFiles = pendingFiles.OrderBy(x => (x.AnalysisThrough + PacketCharacters - 1L) / PacketCharacters)
                    .ThenBy(x => x.Path == "todograph.json" ? 0 : x.Path.EndsWith("/transcript.json", StringComparison.Ordinal) ? 1 : 2).ThenBy(x => x.FileId);
                foreach (var file in pendingFiles)
                {
                    var (text, hash) = await projection.ReadAsync(row, file, token);
                    if (file.ProjectionSha256 is not null && (file.ProjectionSha256 != hash || file.ProjectionCharacters != text.Length))
                        throw new InvalidDataException("Текстовое представление источника изменилось. Старое покрытие не переносится.");
                    file.ProjectionCharacters = text.Length; file.ProjectionSha256 = hash;
                    var end = Math.Min(text.Length, file.AnalysisThrough + remaining);
                    if (row.ProjectionVersion >= 2 && end < text.Length)
                    {
                        end = text.LastIndexOf('\n', end - 1, end - file.AnalysisThrough) + 1;
                        if (end <= file.AnalysisThrough) break; // Next whole bounded unit goes into the next packet.
                    }
                    if (end < text.Length && end > file.AnalysisThrough && char.IsHighSurrogate(text[end - 1])) end--;
                    var slice = new TaskAnalysisSlice(file.FileId, file.SnapshotId, file.Path, file.Sha256, hash, file.AnalysisThrough, end, text.Length);
                    slices.Add(slice); evidence.Add(new { source = slice, text = text[file.AnalysisThrough..end] });
                    remaining -= end - file.AnalysisThrough;
                    if (remaining < 2 || slices.Count == 16) break;
                }
                if (slices.Count > 0)
                    pass = NewPass(row, "Review", slices, new { evidence, sharedContext }, input);
                else
                {
                    var notes = await db.TaskAnalysisPasses.Where(x => x.AnalysisId == id && x.Status == "Completed" && x.ParentPassId == null).OrderBy(x => x.Id).ToArrayAsync(token);
                    if (notes.Length == 1 && notes[0].Kind == "Synthesis")
                    {
                        var blocked = await db.TaskAnalysisPasses.AnyAsync(x => x.AnalysisId == id && x.BlockedReason != null, token);
                        row.Report = Header(input, files.Length, blocked) + notes[0].Conclusion;
                        row.Status = blocked ? "Partial" : "Completed"; row.CompletedAt = DateTimeOffset.UtcNow; row.ActiveTaskId = null;
                        row.Revision++;
                        await db.SaveChangesAsync(token); return;
                    }
                    if (notes.Length == 0) throw new InvalidDataException("Нет сохранённых заключений для итогового синтеза.");
                    var group = new List<TaskAnalysisPassRecord>(); var size = 0;
                    foreach (var note in notes)
                    {
                        if (group.Count > 0 && size + note.Conclusion!.Length > 24000) break;
                        group.Add(note); size += note.Conclusion!.Length;
                        if (group.Count == 12) break;
                    }
                    // Every synthesis output is <=8000 chars, so a multi-node frontier always shrinks.
                    pass = NewPass(row, "Synthesis", group.Select(x => x.Id).ToArray(), new
                    {
                        final = group.Count == notes.Length,
                        notes = group.Select(x => new { passId = x.Id, x.Kind, x.SourcesJson, x.Conclusion, x.BlockedReason,
                            originalAnswerUrl = x.OriginalAnswer == null ? null : TaskAnalysisOutputRepair.OriginalUrl(id, x.Id, row.ProjectId, row.TaskId) }),
                    }, input);
                    await using var grouping = await db.Database.BeginTransactionAsync(token);
                    db.TaskAnalysisPasses.Add(pass); await db.SaveChangesAsync(token);
                    foreach (var child in group) child.ParentPassId = pass.Id;
                    await db.SaveChangesAsync(token); await grouping.CommitAsync(token);
                }
                if (row.BudgetPasses >= row.PassLimit || DateTimeOffset.UtcNow - row.BudgetStartedAt >= TimeSpan.FromMinutes(row.MinuteLimit))
                {
                    // Do not discard a prepared synthesis node/children; resume dispatches that same packet.
                    Pause(row, $"Достигнут лимит цикла: {row.PassLimit} пакетов или {row.MinuteLimit} минут. Выводы сохранены; анализ не завершён.");
                    if (pass.Id == 0) db.TaskAnalysisPasses.Add(pass);
                    await db.SaveChangesAsync(token); return;
                }
                if (pass.Id == 0) db.TaskAnalysisPasses.Add(pass);
                await db.SaveChangesAsync(token);
            }
            if (pass.OutputRepairState == "RecoverOriginal")
            {
                var rejected = await agent.RecoverRejectedAsync(pass, token);
                await SaveOriginalAsync(db, row, pass, rejected, owner, null, token);
                return;
            }
            if (pass.OutputRepairState == "Failed")
            { Pause(row, pass.OutputRepairError ?? "Автоматическая попытка уплотнения исчерпана. Исходный ответ сохранён; повторное чтение пакета не запускалось."); await db.SaveChangesAsync(token); return; }
            var isRepair = pass.OriginalAnswer != null;
            if (isRepair)
            {
                if (pass.OutputRepairState == "CreatingChat")
                    throw new InvalidOperationException("Исход создания чата уплотнения неизвестен. Новый чат автоматически не создаётся; исходный ответ сохранён.");
                pass.OutputRepairInputJson ??= TaskAnalysisOutputRepair.Input(pass);
                if (pass.OutputRepairChatId is null)
                {
                    pass.OutputRepairState = "CreatingChat"; await db.SaveChangesAsync(token);
                    var compact = await chats.CreateAsync(new($"Анализ #{id} · уплотнение вывода {pass.Id}", input.Directory, pass.ChatId), token);
                    pass.OutputRepairChatId = compact.ChatId; pass.OutputRepairState = "Ready"; await db.SaveChangesAsync(token);
                }
            }
            if (!isRepair && pass.Status == "CreatingChat")
                throw new InvalidOperationException("Исход создания чата пакета неизвестен. Пауза без повторного создания; требуется проверить зарегистрированные чаты.");
            if (!isRepair && pass.ChatId is null)
            {
                pass.Status = "CreatingChat"; await db.SaveChangesAsync(token);
                var child = await chats.CreateAsync(new($"Анализ #{id} · пакет {pass.Id}", input.Directory, row.ChatId), token);
                pass.ChatId = child.ChatId; pass.Status = "Pending"; await db.SaveChangesAsync(token);
            }
            var freshDispatch = isRepair ? pass.OutputRepairState != "Running" : pass.Status != "Running";
            if (freshDispatch)
            {
                if (row.BudgetPasses >= row.PassLimit || DateTimeOffset.UtcNow - row.BudgetStartedAt >= TimeSpan.FromMinutes(row.MinuteLimit))
                { Pause(row, "Лимит цикла исчерпан. Продолжение сохранённого пакета требует нового цикла."); await db.SaveChangesAsync(token); return; }
                pass.Status = "Running"; if (isRepair) pass.OutputRepairState = "Running";
                pass.CycleStartedAt = row.BudgetStartedAt; row.BudgetPasses++; row.Revision++; await db.SaveChangesAsync(token);
            }
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
            var available = row.BudgetStartedAt!.Value.AddMinutes(row.MinuteLimit) - DateTimeOffset.UtcNow;
            attempt.CancelAfter(available > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : available > TimeSpan.Zero ? available : TimeSpan.FromMilliseconds(1));
            if (!isRepair && row.Source == "Manual" && pass.Kind == "Review" && !await db.TaskAnalysisPasses.AnyAsync(x => x.AnalysisId == id && x.Kind == "Review" && x.Id < pass.Id, token))
                input = input with { Images = await db.AgentContextImages.AsNoTracking().Where(x => x.TaskAnalysisId == id).OrderBy(x => x.Position)
                    .Select(x => new OpenCodeImageInput(x.FileName, x.ContentType, x.Content)).ToArrayAsync(token) };
            var measuredStart = Stopwatch.GetTimestamp();
            var originalMilliseconds = pass.ProcessingMilliseconds;
            var work = isRepair ? agent.RepairAsync(pass, input, attempt.Token) : agent.RunAsync(pass, input, attempt.Token);
            var pause = ObservePauseAsync(id, owner, attempt.Token);
            try
            {
                if (await Task.WhenAny(work, pause) == pause) { await pause; attempt.Cancel(); }
                var answer = await work;
                attempt.Cancel();
                if (answer.OriginalAnswer != null)
                {
                    await SaveOriginalAsync(db, row, pass, answer, owner,
                        freshDispatch && !answer.Recovered ? (long)Stopwatch.GetElapsedTime(measuredStart).TotalMilliseconds : null, token);
                    return;
                }
                if (pass.Kind == "Review")
                {
                    foreach (var slice in JsonSerializer.Deserialize<TaskAnalysisSlice[]>(pass.SourcesJson, TaskAnalysisEvidence.Json)!)
                    {
                        var file = await db.TaskAnalysisFiles.SingleAsync(x => x.AnalysisId == id && x.FileId == slice.FileId, token);
                        if (file.AnalysisThrough != slice.Offset || file.ProjectionSha256 != slice.ProjectionSha256 || file.Sha256 != slice.SourceSha256)
                            throw new InvalidDataException("Граница очереди или источник пакета изменились.");
                        if (slice.End == slice.TotalCharacters) await projection.VerifyCompletionAsync(row, file, token);
                        file.AnalysisThrough = slice.End;
                    }
                }
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                // CAS fences pause, a newer lease, and stale packet results atomically with notes and source cursors.
                if (await db.TaskAnalyses.Where(x => x.Id == id && x.Status == "Analyzing" && !x.PauseRequested && x.LeaseOwner == owner && x.LeaseUntil > now)
                        .ExecuteUpdateAsync(update => update.SetProperty(x => x.Revision, x => x.Revision + 1), token) != 1)
                { await transaction.RollbackAsync(token); return; }
                pass.Status = "Completed"; pass.Conclusion = answer.Conclusion; pass.BlockedReason = answer.BlockedReason; pass.CompletedAt = DateTimeOffset.UtcNow;
                if (isRepair) pass.OutputRepairState = "Completed";
                pass.ProcessingMilliseconds = freshDispatch && !answer.Recovered && (!isRepair || originalMilliseconds != null)
                    ? (long)Stopwatch.GetElapsedTime(measuredStart).TotalMilliseconds + (isRepair ? originalMilliseconds!.Value : 0) : null;
                if (row.ExecutionVersion == 2)
                {
                    await db.SaveChangesAsync(token);
                    await TaskAnalysisRangeStorage.ReceiptAsync(db, pass, token);
                }
                // Source locations are stored separately and cannot be replaced by model prose.
                row.Report = "# Черновик накопительного анализа\n\nВсе заключения сохраняются отдельно у задачи. Состояние очереди и лимиты показаны выше; черновик не означает завершение разбора.\n\n## Последнее сохранённое заключение\n\n" + answer.Conclusion;
                await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && attempt.IsCancellationRequested)
            {
                attempt.Cancel(); await InterruptAsync(ActiveChat(pass)!.Value, token);
                db.ChangeTracker.Clear(); row = await OwnedAsync(db, id, owner, token);
                pass = await db.TaskAnalysisPasses.SingleAsync(x => x.Id == pass.Id, token);
                pass.Status = "Interrupted"; pass.Attempt++;
                if (isRepair)
                {
                    pass.OutputRepairState = "Failed";
                    pass.OutputRepairError = row.PauseRequested ? "Уплотнение прервано пользователем; исходный ответ сохранён, автоматические повторы остановлены." :
                        "Уплотнение не завершилось до лимита времени. Исходный ответ сохранён; автоматические повторы остановлены.";
                }
                Pause(row, row.PauseRequested ? "Анализ приостановлен пользователем." : "Достигнут лимит времени пакета/цикла. Заключения сохранены, разбор не завершён.");
                await db.SaveChangesAsync(token);
            }
            finally
            {
                attempt.Cancel();
                try { await pause; } catch (OperationCanceledException) { }
                if (!work.IsCompleted) try { await work; } catch (OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or InvalidDataException or JsonException or UnauthorizedAccessException or IOException or OperationCanceledException)
        {
            db.ChangeTracker.Clear(); row = await OwnedAsync(db, id, owner, token);
            var pending = await db.TaskAnalysisPasses.Where(x => x.AnalysisId == id && x.Status == "Running").FirstOrDefaultAsync(token);
            if (pending is not null && ActiveChat(pending) is { } child && error is not UnauthorizedAccessException)
            {
                try { await InterruptAsync(child, token); }
                catch (Exception stopError) when (stopError is HttpRequestException or InvalidOperationException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    row.Status = "Pausing"; row.PauseRequested = true; row.PauseReason = "Остановка модели не подтверждена: " + stopError.Message;
                    row.Revision++; await db.SaveChangesAsync(token); return;
                }
            }
            // Keep a nonterminal, resumable error instead of issuing a partial audit to the coordinator.
            if (pending is not null)
            {
                if (pending.OutputRepairState == "Running" && error is (InvalidDataException or JsonException))
                { pending.OutputRepairState = "Failed"; pending.OutputRepairError = error.Message; }
                pending.Status = "Interrupted"; pending.Attempt++;
            }
            Pause(row, error.Message); await db.SaveChangesAsync(token);
        }
    }

    private static async Task SaveOriginalAsync(TodoGraphDbContext db, TaskAnalysisRecord row, TaskAnalysisPassRecord pass,
        TaskAnalysisPacketResult answer, string owner, long? milliseconds, CancellationToken token)
    {
        if (answer.OriginalAnswer is null) throw new InvalidDataException("Исходный oversized ответ отсутствует.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (await db.TaskAnalyses.Where(item => item.Id == row.Id && item.Status == "Analyzing" && !item.PauseRequested && item.LeaseOwner == owner && item.LeaseUntil > now)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.Revision, item => item.Revision + 1), token) != 1)
        { await transaction.RollbackAsync(token); return; }
        pass.OriginalAnswer = answer.OriginalAnswer;
        pass.OriginalAnswerAttempt = pass.OutputRepairState == "RecoverOriginal" ? pass.OriginalAnswerAttempt : pass.Attempt;
        pass.OutputRepairState = "Pending"; pass.Status = "RepairPending"; pass.ProcessingMilliseconds = milliseconds;
        await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
    }

    private static Guid? ActiveChat(TaskAnalysisPassRecord pass) => pass.OutputRepairState == "Running" ? pass.OutputRepairChatId : pass.ChatId;

    private static TaskAnalysisPassRecord NewPass(TaskAnalysisRecord row, string kind, object sources, object content, TaskAnalysisInput input)
        => new() { AnalysisId = row.Id, Kind = kind, CreatedAt = DateTimeOffset.UtcNow,
            InputJson = PacketInput(row, kind, content, input), SourcesJson = JsonSerializer.Serialize(sources, TaskAnalysisEvidence.Json) };

    public static string PacketInput(TaskAnalysisRecord row, string kind, object content, TaskAnalysisInput input)
    {
        var json = JsonSerializer.Serialize(new { mode = kind, analysisId = row.Id,
            representation = Representation(row.ProjectionVersion), input.CapturedAt, input.IsInterim,
            sourceLimits = input.Gaps.GroupBy(x => new { x.Status, x.Reason }).Select(x => new { x.Key.Status, x.Key.Reason, count = x.Count() }), input.Comment,
            rule = "Only host-pinned historical evidence. No new authority. All remaining packets are scheduled by the host.", content }, PacketJson);
        var byteLimit = row.ProjectionVersion >= 3 ? TaskAnalysisSharedPackets.InputBytes : 96 * 1024;
        if (Encoding.UTF8.GetByteCount(json) > byteLimit) throw new InvalidDataException($"Пакет превышает {byteLimit / 1024} КиБ; данные не обрезаны.");
        return json;
    }

    public static string Representation(int version) => version >= 3 ? TaskAnalysisSharedProjection.Format :
        version == 2 ? TaskAnalysisCompactProjection.Format : "full-json-text-projection-v1";

    private async Task ObservePauseAsync(long id, string owner, CancellationToken token)
    {
        while (true)
        {
            await Task.Delay(500, token); await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!await db.TaskAnalyses.AsNoTracking().AnyAsync(x => x.Id == id && x.LeaseOwner == owner && x.LeaseUntil > now && !x.PauseRequested && x.Status == "Analyzing", token)) return;
        }
    }

    private Task InterruptAsync(Guid chatId, CancellationToken token) => agent.InterruptAsync(chatId, token);
    private static void Pause(TaskAnalysisRecord row, string reason)
    {
        row.Status = "Paused"; row.ActiveTaskId = null; row.PauseRequested = false; row.PauseReason = reason; row.Revision++;
        row.CompletedAt = null;
    }
    private static Task<TaskAnalysisRecord> OwnedAsync(TodoGraphDbContext db, long id, string owner, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return db.TaskAnalyses.SingleAsync(x => x.Id == id && x.LeaseOwner == owner && x.LeaseUntil > now && x.Cumulative && x.ActiveTaskId != null, token);
    }
    private static string Header(TaskAnalysisInput input, int files, bool blocked) =>
        $"> {(input.IsInterim ? "Промежуточный" : "Итоговый")} срез на {input.CapturedAt:O}. Очередь {files} доступных файлов обработана; " +
        $"{(blocked ? "есть заблокированные части" : "разбор доступной текстовой проекции завершён")}. " +
        $"Границы источников: {input.Gaps.Length}; изображения не проверены визуально. Это анализ свидетельств, не приёмка кода или повторное тестирование UI.\n\n";
}
