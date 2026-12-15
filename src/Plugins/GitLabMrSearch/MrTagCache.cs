using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

internal sealed class MrTagCache(IServiceScopeFactory scopes, MrTagSnapshots snapshots, SearchCapacity capacity) : BackgroundService
{
    private const string Owner = "gitlab-mr-search";
    private const int QueueLimit = 32, ProjectOutstandingLimit = 4, ErrorLimit = 64;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    // When both are needed, take snapshotGate first. Admission never takes it.
    private readonly object snapshotGate = new();
    private readonly object gate = new();
    private readonly Dictionary<Address, Job> active = [];
    private readonly LinkedList<(Address Address, Job Job, string Message)> errors = new();
    private readonly Channel<Job> queue = Channel.CreateBounded<Job>(new BoundedChannelOptions(QueueLimit)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.Wait
    });

    private sealed record Address(Guid Project, string Directory, string Branch);

    private sealed record Job(Address Address, string Repository)
    {
        public Guid AttemptId { get; } = Guid.NewGuid();
        public bool Running { get; set; }
    }

    internal static bool ValidAddress(string? directory, string? branch)
    {
        if (directory is not { Length: > 0 and <= 32768 } || branch is not { Length: > 0 and <= 1024 } ||
            branch is "@" or "HEAD" || branch[0] == '-' || branch.EndsWith('.') ||
            branch.Contains("..", StringComparison.Ordinal) || branch.Contains("@{", StringComparison.Ordinal) ||
            branch.Any(c => c <= ' ' || c == '\u007f' || "~^:?*[\\".Contains(c)) ||
            branch.Split('/').Any(part => part.Length == 0 || part.StartsWith('.') || part.EndsWith(".lock", StringComparison.Ordinal))) return false;
        try { return directory == PluginGit.Address(directory); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    internal static async Task<string> RepositoryAsync(IServiceProvider services, Guid project, CancellationToken token)
    {
        if (project == Guid.Empty || !services.GetRequiredService<IPluginProjectScope>().Allows(Owner, project) ||
            !await services.GetRequiredService<IPluginProjectAvailability>().EnabledAsync(Owner, project, token))
            throw new InvalidOperationException("Поиск MR недоступен для этого проекта.");
        return PluginGit.Address(await services.GetRequiredService<IPluginProjectContext>().RepositoryAsync(project, token));
    }

    internal (JsonObject Row, int Status) Enqueue(Guid project, string repository, string directory, string branch, CancellationToken token)
    {
        var address = new Address(project, directory, branch);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (active.TryGetValue(address, out var existing))
                return Paths.Equals(existing.Repository, repository)
                    ? (JobRow(existing), 202)
                    : (new() { ["error"] = "Репозиторий изменился. Дождитесь завершения предыдущего запроса." }, 409);
            if (active.Keys.Count(key => key.Project == project) >= ProjectOutstandingLimit)
                return (new() { ["error"] = $"В этом проекте уже проверяются или ожидают проверки {ProjectOutstandingLimit} worktree. Дождитесь завершения и повторите вручную." }, 429);
            var job = new Job(address, repository);
            token.ThrowIfCancellationRequested();
            if (!queue.Writer.TryWrite(job))
                return (new() { ["error"] = "Очередь поиска MR заполнена или остановлена. Повторите вручную позже." }, 429);
            active.Add(address, job);
            ForgetError(address);
            return (JobRow(job), 202);
        }
    }

    public JsonObject Read(Guid project, string repository)
    {
        repository = PluginGit.Address(repository);
        lock (snapshotGate)
        {
            var (snapshot, storageError) = snapshots.Read(project, repository);
            var rows = new Dictionary<Address, JsonObject>();
            if (snapshot?["snapshot"]?["rows"] is JsonArray saved)
                foreach (var item in saved.OfType<JsonObject>())
                {
                    var key = new Address(project, item["path"]!.GetValue<string>(), item["branch"]!.GetValue<string>());
                    var row = item.DeepClone().AsObject();
                    row.Remove("pending"); // A legacy sweep is data, never an instruction to resume.
                    row["state"] = row["error"] is not null ? "Error" : row["observedAt"] is not null ? "Ready" : "Unknown";
                    rows[key] = row;
                }

            bool ForRepository(Job job) => job.Address.Project == project && Paths.Equals(job.Repository, repository);
            void Overlay(Job job, string? error = null)
            {
                if (!rows.TryGetValue(job.Address, out var row)) rows[job.Address] = row = JobRow(job);
                row["state"] = error is not null ? "Error" : job.Running ? "Running" : "Queued";
                row["attemptId"] = job.AttemptId;
                row["error"] = error;
            }
            var updating = false;
            lock (gate)
            {
                foreach (var (_, job, message) in errors) if (ForRepository(job)) Overlay(job, message);
                foreach (var job in active.Values)
                    if (ForRepository(job)) { Overlay(job); updating = true; }
            }
            return new JsonObject
            {
                ["updating"] = updating,
                ["observedAt"] = snapshot?["updatedAt"]?.DeepClone(),
                ["storageError"] = storageError,
                ["snapshot"] = new JsonObject { ["rows"] = new JsonArray(rows.Values.ToArray()) }
            };
        }
    }

    private static JsonObject JobRow(Job job) => new()
    {
        ["path"] = job.Address.Directory, ["branch"] = job.Address.Branch, ["attemptId"] = job.AttemptId,
        ["state"] = job.Running ? "Running" : "Queued", ["observedAt"] = null, ["error"] = null
    };

    private void ForgetError(Address address)
    {
        for (var entry = errors.First; entry is not null; entry = entry.Next)
            if (entry.Value.Address == address) { errors.Remove(entry); break; }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await queue.Reader.WaitToReadAsync(stoppingToken))
            {
                // Do not dequeue or mark Running while interactive finds occupy all slots.
                await capacity.Slots.WaitAsync(stoppingToken);
                try
                {
                    Job job;
                    lock (gate)
                    {
                        if (!queue.Reader.TryRead(out var next)) continue;
                        job = next;
                        job.Running = true;
                    }
                    await RunAsync(job, stoppingToken);
                }
                finally { capacity.Slots.Release(); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            lock (gate)
            {
                queue.Writer.TryComplete();
                while (queue.Reader.TryRead(out _)) { }
                active.Clear();
            }
        }
    }

    private async Task RunAsync(Job job, CancellationToken stoppingToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        // Two exact Git observations measured ~40 s each, plus remote reads and GitLab.
        budget.CancelAfter(TimeSpan.FromSeconds(180));
        var token = budget.Token;
        var project = job.Address.Project;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await DemandRepository(token);
            var result = await services.GetRequiredService<WorktreeMrSearch>()
                .FindTagAsync(project, job.Repository, job.Address.Directory, job.Address.Branch, DemandRepository, token);
            if (!string.IsNullOrEmpty(result.Warning)) throw new InvalidOperationException(result.Warning);
            var open = result.Candidates.Where(mr => mr.State is "opened" or "locked").ToArray();
            var items = open.Length == 0 ? result.Candidates.ToArray() : open;
            if (items.Length > 100) throw new InvalidOperationException("Найдено более 100 MR. Уточните поиск в GitLab.");
            // Bound the text before constructing the serialized row (JSON escaping costs at most 6 bytes/char).
            if (items.Sum(mr => (long)mr.Url.Length + mr.Project.Length + mr.Title.Length + mr.SourceBranch.Length + mr.TargetBranch.Length) > 160_000)
                throw new InvalidOperationException("Данные MR слишком велики для тега; прежний результат сохранён.");
            var row = JobRow(job);
            row["path"] = result.Directory;
            row["items"] = JsonSerializer.SerializeToNode(items, SearchJson.Default.MrCandidateArray);
            row.Remove("state");
            await DemandRepository(token);
            lock (snapshotGate)
            {
                token.ThrowIfCancellationRequested();
                row["observedAt"] = DateTimeOffset.UtcNow;
                snapshots.Save(project, job.Repository, row);
                // A GET sees old data + Running or the saved result + completed, never a mix.
                lock (gate) active.Remove(job.Address);
            }

            async Task DemandRepository(CancellationToken ct)
            {
                if (!Paths.Equals(job.Repository, await RepositoryAsync(services, project, ct)))
                    throw new InvalidOperationException("Репозиторий проекта изменился. Обновите список worktree.");
            }
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested && error is not OutOfMemoryException)
        {
            var message = token.IsCancellationRequested || error is OperationCanceledException
                ? "Истекло время проверки MR. Повторите вручную."
                : error is ArgumentException or InvalidOperationException ? error.Message
                : "Не удалось прочитать или сохранить результат MR. Проверьте доступ и повторите вручную.";
            lock (gate)
            {
                errors.AddLast((job.Address, job, message.Length <= 1024 ? message : message[..1024]));
                if (errors.Count > ErrorLimit) errors.RemoveFirst();
                active.Remove(job.Address);
            }
        }
    }
}
