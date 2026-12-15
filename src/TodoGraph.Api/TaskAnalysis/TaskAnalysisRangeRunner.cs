using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

/// <summary>One leased coordinator, a bounded visit of persisted packets, independent contexts per worker.</summary>
public sealed class TaskAnalysisRangeRunner(IServiceScopeFactory scopes, TaskAnalysisProjection projection,
    TaskAnalysisPacketAgent agent, IChatSessions chats, TaskAnalysisCumulative cumulative)
{
    public async Task ProcessAsync(long id, string owner, CancellationToken host)
    {
        using var visit = CancellationTokenSource.CreateLinkedTokenSource(host);
        var work = new List<Task>(); Task? watch = null;
        try
        {
            TaskAnalysisRecord row;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); row = await Owned(db, id, owner, host);
                if (row.Status == "Pausing" || row.PauseRequested || Expired(row)) { await PauseAll(id, owner, row.PauseReason ?? "Достигнут лимит времени цикла.", host); return; }
            }
            var jobs = await Prepare(id, owner, Math.Clamp(row.ConcurrencyLimit, 1, 4), host);
            if (jobs.Length == 0)
            {
                await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                row = await Owned(db, id, owner, host);
                if (row.BudgetPasses >= row.PassLimit) { await PauseAll(id, owner, "Лимит цикла исчерпан. Все выводы сохранены.", host); return; }
                if (await db.TaskAnalysisFiles.AnyAsync(f => f.AnalysisId == id && f.AnalysisThrough != f.ProjectionCharacters, host))
                    throw new InvalidDataException("Нет готового диапазона при неполном coverage; источники не пропущены.");
                // Existing ALL-note synthesis remains serial, with its original budget/repair and provenance contracts.
                await cumulative.ProcessAsync(id, owner, host); return;
            }
            watch = Watch(id, owner, visit);
            foreach (var pass in jobs)
                work.Add(Task.Run(async () =>
                {
                    try { await RunOne(id, owner, row.ExecutionEpoch, pass, visit.Token); }
                    catch { visit.Cancel(); throw; }
                }, visit.Token));
            await Task.WhenAll(work);
            visit.Cancel();
            if (watch != null) await watch;
            await using var finalScope = scopes.CreateAsyncScope(); var final = await Owned(finalScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), id, owner, host);
            if (final.BudgetPasses >= final.PassLimit) await PauseAll(id, owner, "Лимит цикла исчерпан. Все выводы сохранены.", host);
        }
        catch (OperationCanceledException) when (host.IsCancellationRequested)
        {
            visit.Cancel();
            try { await Task.WhenAll(work); } catch (Exception) { }
            throw; // Release the coordinator only after all local workers stop; native IDs remain recoverable.
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or HttpRequestException or IOException or JsonException or OperationCanceledException or UnauthorizedAccessException)
        {
            visit.Cancel();
            try { await Task.WhenAll(work); } catch (Exception) { }
            await PauseAll(id, owner, error is OperationCanceledException ? "Пауза пользователя или лимит времени. Выводы сохранены." : error.Message, host);
        }
        finally { visit.Cancel(); if (watch != null) try { await watch; } catch (OperationCanceledException) { } }
    }

    async Task<long[]> Prepare(long id, string owner, int slots, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(token); var row = await Owned(db, id, owner, token);
        var pending = await db.TaskAnalysisPasses.Where(p => p.AnalysisId == id && p.Kind == "Review" && p.Status != "Completed").OrderBy(p => p.Id).ToListAsync(token);
        if (pending.Any(p => p.Status is "CreatingChat" or "OutcomeUnknown" || p.OutputRepairState is "CreatingChat" or "Failed" or "RecoverOriginal"))
            throw new InvalidOperationException("Исход чата или уплотнения неоднозначен; автоматический новый вызов запрещён.");
        if (pending.Count > slots) throw new InvalidDataException("Нельзя уменьшить число слотов до завершения прежних операций.");
        var files = await db.TaskAnalysisFiles.AsNoTracking().Where(f => f.AnalysisId == id).ToArrayAsync(token);
        foreach (var file in files)
        {
            var end = await db.TaskAnalysisRanges.Where(r => r.AnalysisId == id && r.FileId == file.FileId).MaxAsync(r => (int?)r.End, token);
            file.AnalysisThrough = Math.Max(file.AnalysisThrough, end ?? 0); // Local planning cursor only; never SaveChanges on these detached files.
        }
        var input = JsonSerializer.Deserialize<TaskAnalysisInput>(row.InputJson!, TaskAnalysisEvidence.Json)!;
        while (pending.Count < slots && row.BudgetPasses + pending.Count < row.PassLimit && files.Any(f => f.AnalysisThrough < f.ProjectionCharacters))
        {
            TaskAnalysisSharedPacket packet;
            try { packet = await TaskAnalysisSharedPackets.ReadAsync(db, projection, row, files, token); }
            catch (InvalidDataException error) when (pending.Count > 0 && error.Message.StartsWith("Нет готового whole-unit пакета", StringComparison.Ordinal)) { break; } // Canonical evidence may be reserved, but is NOT accepted yet.
            var pass = new TaskAnalysisPassRecord { AnalysisId = id, Kind = "Review", CreatedAt = DateTimeOffset.UtcNow,
                InputJson = TaskAnalysisCumulative.PacketInput(row, "Review", new { packet.Evidence, packet.SharedContext }, input),
                SourcesJson = JsonSerializer.Serialize(packet.Slices, TaskAnalysisEvidence.Json) };
            db.TaskAnalysisPasses.Add(pass); await db.SaveChangesAsync(token);
            var texts = new Dictionary<int, string>();
            foreach (var slice in packet.Slices) texts[slice.FileId] = (await projection.ReadAsync(row, files.Single(f => f.FileId == slice.FileId), token)).Text;
            await TaskAnalysisRangeStorage.ReserveAsync(db, pass, packet.Slices, texts, token); pending.Add(pass);
            foreach (var slice in packet.Slices) files.Single(f => f.FileId == slice.FileId).AnalysisThrough = slice.End;
        }
        await tx.CommitAsync(token); return pending.Select(p => p.Id).ToArray();
    }

    async Task RunOne(long id, string owner, long epoch, long passId, CancellationToken token)
    {
        TaskAnalysisRecord row; TaskAnalysisPassRecord pass; TaskAnalysisInput input;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); row = await Owned(db, id, owner, token);
            pass = await db.TaskAnalysisPasses.SingleAsync(p => p.Id == passId && p.AnalysisId == id, token);
            input = JsonSerializer.Deserialize<TaskAnalysisInput>(row.InputJson!, TaskAnalysisEvidence.Json)!;
            var slices = JsonSerializer.Deserialize<TaskAnalysisSlice[]>(pass.SourcesJson, TaskAnalysisEvidence.Json)!;
            var reserved = await db.TaskAnalysisRanges.Where(r => r.PassId == passId).ToArrayAsync(token);
            if (slices.Length != reserved.Length || slices.Any(s => !reserved.Any(r => r.FileId == s.FileId && r.Offset == s.Offset && r.End == s.End && r.SnapshotId == s.SnapshotId && r.SourceSha256 == s.SourceSha256 && r.ProjectionSha256 == s.ProjectionSha256)))
                throw new InvalidDataException("SourcesJson не совпал с закреплёнными диапазонами.");
            foreach (var slice in slices)
            {
                var file = await db.TaskAnalysisFiles.SingleAsync(f => f.AnalysisId == id && f.FileId == slice.FileId, token);
                var (text, hash) = await projection.ReadAsync(row, file, token);
                if (hash != slice.ProjectionSha256 || text.Length != slice.TotalCharacters) throw new InvalidDataException("Источник изменился перед вызовом.");
            }
            var repair = pass.OriginalAnswer != null;
            if (repair && pass.OutputRepairChatId == null || !repair && pass.ChatId == null)
            {
                if (repair) { pass.OutputRepairInputJson ??= TaskAnalysisOutputRepair.Input(pass); pass.OutputRepairState = "CreatingChat"; }
                else pass.Status = "CreatingChat";
                await Guard(db, row, owner, epoch, token); await db.SaveChangesAsync(token);
                var chat = await chats.CreateAsync(new($"Анализ #{id} · {(repair ? "уплотнение" : "диапазон")} {pass.Id}", input.Directory, repair ? pass.ChatId : row.ChatId), token);
                if (repair) { pass.OutputRepairChatId = chat.ChatId; pass.OutputRepairState = "Ready"; }
                else { pass.ChatId = chat.ChatId; pass.Status = "Pending"; }
                await Guard(db, row, owner, epoch, token); await db.SaveChangesAsync(token);
            }
        }
        var isRepair = pass.OriginalAnswer != null;
        var fresh = isRepair ? pass.OutputRepairState != "Running" : pass.Status != "Running";
        if (fresh)
        {
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(token); row = await Owned(db, id, owner, token);
            if (row.BudgetPasses >= row.PassLimit) return;
            await Guard(db, row, owner, epoch, token);
            row.BudgetPasses++; row.Revision++;
            pass = await db.TaskAnalysisPasses.SingleAsync(p => p.Id == passId, token);
            pass.Status = "Running"; pass.CycleStartedAt = row.BudgetStartedAt;
            if (isRepair) pass.OutputRepairState = "Running";
            await db.SaveChangesAsync(token); await tx.CommitAsync(token);
        }
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        var available = row.BudgetStartedAt!.Value.AddMinutes(row.MinuteLimit) - DateTimeOffset.UtcNow;
        attempt.CancelAfter(available > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : available > TimeSpan.Zero ? available : TimeSpan.FromMilliseconds(1));
        var start = Stopwatch.GetTimestamp(); var originalTime = pass.ProcessingMilliseconds;
        TaskAnalysisPacketResult answer;
        try { answer = isRepair ? await agent.RepairAsync(pass, input, attempt.Token, recoverOnly: !fresh) : await agent.RunAsync(pass, input, attempt.Token, recoverOnly: !fresh); }
        catch (TaskAnalysisOutcomeUnknownException)
        {
            await using var unknownScope = scopes.CreateAsyncScope(); var unknownDb = unknownScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await unknownDb.TaskAnalysisPasses.Where(p => p.Id == passId && p.Attempt == pass.Attempt &&
                unknownDb.TaskAnalyses.Any(a => a.Id == id && a.LeaseOwner == owner && a.ExecutionEpoch == epoch))
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, "OutcomeUnknown"), token);
            throw;
        }
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(token); row = await Owned(db, id, owner, token); await Guard(db, row, owner, epoch, token);
            var saved = await db.TaskAnalysisPasses.SingleAsync(p => p.Id == passId, token);
            if (saved.Attempt != pass.Attempt || saved.Status != "Running" || saved.InputJson != pass.InputJson || saved.SourcesJson != pass.SourcesJson)
                throw new InvalidDataException("Попытка или закреплённый input изменились; ответ не принят.");
            var measured = fresh && !answer.Recovered ? (long?)Stopwatch.GetElapsedTime(start).TotalMilliseconds : null;
            if (answer.OriginalAnswer != null)
            {
                saved.OriginalAnswer = answer.OriginalAnswer; saved.OriginalAnswerAttempt = saved.Attempt;
                saved.OutputRepairState = "Pending"; saved.Status = "RepairPending"; saved.ProcessingMilliseconds = measured;
            }
            else
            {
                foreach (var slice in JsonSerializer.Deserialize<TaskAnalysisSlice[]>(saved.SourcesJson, TaskAnalysisEvidence.Json)!)
                    if (slice.End == slice.TotalCharacters) await projection.VerifyCompletionAsync(row, await db.TaskAnalysisFiles.SingleAsync(f => f.AnalysisId == id && f.FileId == slice.FileId, token), token);
                saved.Conclusion = answer.Conclusion; saved.BlockedReason = answer.BlockedReason; saved.Status = "Completed"; saved.CompletedAt = DateTimeOffset.UtcNow;
                if (isRepair) saved.OutputRepairState = "Completed";
                saved.ProcessingMilliseconds = isRepair ? measured != null && originalTime != null ? measured + originalTime : null : measured;
                await db.SaveChangesAsync(token); await TaskAnalysisRangeStorage.ReceiptAsync(db, saved, token);
                row.Report = "# Черновик накопительного анализа\n\nДиапазоны могут завершаться вне очереди. Все выводы сохранены отдельно; это не завершение полного разбора.\n\n" + answer.Conclusion;
            }
            row.Revision++; await db.SaveChangesAsync(token); await tx.CommitAsync(token);
        }
    }

    async Task Watch(long id, string owner, CancellationTokenSource visit)
    {
        try
        {
            while (!visit.IsCancellationRequested)
            {
                await Task.Delay(200, visit.Token); await using var scope = scopes.CreateAsyncScope();
                var row = await Owned(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), id, owner, visit.Token);
                if (row.PauseRequested || row.Status != "Analyzing" || Expired(row)) { visit.Cancel(); return; }
            }
        }
        catch (OperationCanceledException) when (visit.IsCancellationRequested) { }
        catch { visit.Cancel(); throw; }
    }

    async Task PauseAll(long id, string owner, string reason, CancellationToken token)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await Owned(db, id, owner, token);
            row.Status = "Pausing"; row.PauseRequested = true; row.ExecutionEpoch++; row.PauseReason = reason; row.Revision++;
            await db.SaveChangesAsync(token);
        }
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var passes = await db.TaskAnalysisPasses.Where(p => p.AnalysisId == id && p.Status != "Completed").ToArrayAsync(token);
            foreach (var pass in passes)
            {
                var chat = pass.OutputRepairState == "Running" ? pass.OutputRepairChatId : pass.Status == "Running" ? pass.ChatId : null;
                if (chat != null) await agent.InterruptAsync(chat.Value, token);
                if (pass.Status == "Running") { pass.Status = "Interrupted"; pass.Attempt++; }
                if (pass.OutputRepairState == "Running") { pass.OutputRepairState = "Failed"; pass.OutputRepairError = "Уплотнение прервано; original сохранён, автоматический повтор запрещён."; }
            }
            var row = await Owned(db, id, owner, token);
            row.Status = "Paused"; row.PauseRequested = false; row.ActiveTaskId = null; row.CompletedAt = null;
            await db.SaveChangesAsync(token);
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await Owned(db, id, owner, token); row.PauseReason = "Остановка всех native turn не подтверждена: " + error.Message; await db.SaveChangesAsync(token);
        }
    }

    static bool Expired(TaskAnalysisRecord row) => row.BudgetStartedAt != null && DateTimeOffset.UtcNow >= row.BudgetStartedAt.Value.AddMinutes(row.MinuteLimit);
    static async Task Guard(TodoGraphDbContext db, TaskAnalysisRecord row, string owner, long epoch, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (row.PauseRequested || row.Status != "Analyzing" || row.ExecutionEpoch != epoch || Expired(row) ||
            await db.TaskAnalyses.Where(a => a.Id == row.Id && a.LeaseOwner == owner && a.LeaseUntil > now && a.ExecutionEpoch == epoch && a.Status == "Analyzing" && !a.PauseRequested)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.Revision, a => a.Revision + 1), token) != 1)
            throw new OperationCanceledException("Analysis epoch/lease/pause fence rejected this operation.");
    }
    static Task<TaskAnalysisRecord> Owned(TodoGraphDbContext db, long id, string owner, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return db.TaskAnalyses.SingleAsync(a => a.Id == id && a.LeaseOwner == owner && a.LeaseUntil > now && a.ActiveTaskId != null, token);
    }
}
