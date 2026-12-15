using System.Text.Json;
using System.Text.Json.Nodes;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed partial class WorkshopFileTools
{
    private sealed class VerificationJob(string key, TaskCompletionSource<WorkshopVerificationReport> admitted, Task<PluginReceipt> work)
    {
        public string Key { get; } = key;
        public TaskCompletionSource<WorkshopVerificationReport> Admitted { get; } = admitted;
        public Task<PluginReceipt> Work { get; } = work;
        public bool Reported { get; set; }
    }
    private readonly object jobsGate = new();
    private readonly Dictionary<Guid, VerificationJob> verificationJobs = new();
    private readonly HashSet<Guid> recoveredChecks = new();

    // The caller only waits for durable admission. Work belongs to this lease's
    // stopped token, not the lifetime/deadline of an individual MCP request.
    public async Task<PluginReceipt> QueueVerificationAsync(Guid requestId, string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); stopped.Token.ThrowIfCancellationRequested();
        VerificationJob job;
        lock (jobsGate)
        {
            if (verificationJobs.TryGetValue(requestId, out var previous))
            {
                if (previous.Key != key) throw new InvalidOperationException("RequestId проверки уже связан с другим пакетом.");
                job = previous;
            }
            else
            {
                if (verificationJobs.Values.Any(item => !item.Work.IsCompleted))
                    throw new InvalidOperationException("В этом поручении уже есть активная host-проверка. Новая проверка не принята. Верни outcome Continue: host дождётся исходного результата без нового сообщения пользователя.");
                if (verificationJobs.Count >= 32) throw new InvalidOperationException("Достигнут предел 32 проверок в одном поручении; исходники и результаты сохранены.");
                var admitted = new TaskCompletionSource<WorkshopVerificationReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                job = new(key, admitted, VerifyCoreAsync(requestId, key, stopped.Token, admitted));
                verificationJobs.Add(requestId, job);
            }
        }
        try
        {
            await Task.WhenAny(job.Work, job.Admitted.Task).WaitAsync(token);
            if (job.Work.IsCompleted) return await job.Work;
            return new(requestId, "Pending", "Host выполняет принятую проверку. Не опрашивай моделью и не создавай новый ID; верни outcome Continue для автоматического продолжения по результату.", await job.Admitted.Task);
        }
        catch when (job.Work.IsFaulted && !job.Admitted.Task.IsCompleted)
        {
            // Preflight denial is not execution. Do not retain a phantom job that
            // would prevent correcting owner_rules/arguments within this turn.
            lock (jobsGate) verificationJobs.Remove(requestId);
            throw;
        }
    }

    public async Task<WorkshopVerificationFeedback?> WaitForVerificationAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        KeyValuePair<Guid, VerificationJob>[] jobs;
        lock (jobsGate) jobs = verificationJobs.Where(item => !item.Value.Reported).ToArray();
        var results = new List<(Guid Id, string Key, string State, WorkshopVerificationReport? Report, string? Error)>();
        var waiting = new List<WorkshopVerificationReport>();
        foreach (var (id, job) in jobs)
        {
            var receipt = await job.Work.WaitAsync(token);
            var report = receipt.Result is null ? null : JsonSerializer.SerializeToNode(receipt.Result, WorkshopVerification.Json)!.Deserialize<WorkshopVerificationReport>(WorkshopVerification.Json);
            results.Add((id, job.Key, receipt.State, report, receipt.Message));
            lock (jobsGate) { job.Reported = true; recoveredChecks.Add(id); }
        }
        if (results.Count == 0)
        {
            // A restarted lease has no in-memory tasks. Do not reconstruct a
            // Queued/Running/unknown execution. Only known addressed Waiting may
            // take the existing exact-ID recovery path after model owner_rules.
            var reports = WorkshopVerification.Reports(receipts).GroupBy(report => report.Key).Select(group => group.Last()).ToArray();
            var fresh = reports.Where(report => !recoveredChecks.Contains(report.RequestId)).ToArray();
            if (fresh.Length == 0) return null;
            foreach (var report in fresh)
            {
                recoveredChecks.Add(report.RequestId);
                if (report.Status == "Waiting" && report.InboxRequestId is not null && KnownWaiting(report))
                {
                    waiting.Add(report); continue;
                }
                results.Add((report.RequestId, report.Key, report.Status is "Passed" or "Failed" or "Blocked" or "Cancelled" or "Deferred" ? "Completed" : "Unknown", report, null));
            }
        }
        var latest = results.GroupBy(item => item.Key).Select(group => group.Last()).ToArray();
        var blocked = latest.FirstOrDefault(item => item.State != "Completed" || item.Report?.Status is not ("Passed" or "Failed"));
        var lines = string.Join('\n', results.Select(item => "requestId=" + item.Id + "; key=" + item.Key + "; receipt=" + item.State + "; check=" + (item.Report?.Status ?? "Unknown")));
        if (blocked != default)
            return new(false, blocked.State == "Completed" ? blocked.Report?.Message ?? "Host-проверка остановлена." : "Исход прежней host-проверки не подтверждён. Сохранённое состояние «" + (blocked.Report?.Status ?? "Unknown") + "» не означает активную работу. Нужна адресная сверка исходной квитанции; автоматический повтор запрещён.", lines + "\n" + blocked.Error + "\nЭто конкретный blocker, не готовность. Исходные квитанции/запросы сохраняются; Stop, отказ и неизвестное исполнение не повторять.");
        if (waiting.Count > 0)
            return new(true, "Сохранён исходный адресный запрос настройки.", "Прочитай owner_rules при восстановлении, затем вызови plugin_verify с ИСХОДНЫМИ аргументами: " + string.Join("; ", waiting.Select(report => "requestId=" + report.RequestId + ", key=" + report.Key)) + ". Это сверка/продолжение известного Waiting того же снимка, не новая проверка. Не создавай другой UUID и не отвечай за человека.");
        return new(true, "Host-проверка завершена; продолжение исходного поручения.", lines + "\nПолный результат получи через plugin_verify с ТЕМ ЖЕ requestId/key: это replay сохранённой квитанции, не повтор исполнения. Failed — исправь диагностику и проверь новый снимок с новым UUID в этом же поручении. Passed — выполни оставшиеся необходимые шаги и отчитайся; не проси пользователя продолжить. Новые права или установка не разрешены.");

        bool KnownWaiting(WorkshopVerificationReport report)
        {
            var file = Path.Combine(receipts, "checks", report.RequestId.ToString("N") + ".json");
            if (!File.Exists(file)) return false;
            PluginGit.DemandPlain(file);
            var receipt = JsonNode.Parse(File.ReadAllText(file))!;
            return receipt["state"]?.GetValue<string>() == "Pending" && JsonNode.Parse(receipt["payload"]!.GetValue<string>())?["key"]?.GetValue<string>() == report.Key;
        }
    }

    private async Task DrainVerificationJobsAsync()
    {
        Task<PluginReceipt>[] jobs;
        lock (jobsGate) jobs = verificationJobs.Values.Select(job => job.Work).ToArray();
        foreach (var job in jobs)
            try { await job; }
            catch (Exception error) when (error is not OutOfMemoryException)
            { System.Diagnostics.Trace.TraceError("Owned workshop verification task finished with error during cleanup: {0}", error.Message); }
    }

    private void DemandNoActiveVerification()
    {
        lock (jobsGate)
            if (verificationJobs.Values.Any(job => !job.Work.IsCompleted))
                throw new InvalidOperationException("Host-проверка ещё выполняется; исходники не изменены. Чтение доступно. Верни outcome Continue, чтобы host дождался результата перед следующими изменениями.");
    }
}
