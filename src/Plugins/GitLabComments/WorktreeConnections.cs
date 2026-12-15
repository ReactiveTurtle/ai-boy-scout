using System.Text.Json;
using System.Text.Json.Serialization;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed record WorktreeMrBinding(string Directory, string Identity, string Branch, Guid SubscriptionId, string Revision, IReadOnlyList<Guid> Previous);
public sealed record WorktreeMrView(string Directory, string? Branch, string? Head, string Token, string Revision,
    bool IsCurrent, string? Warning, SubscriptionView? Subscription, IReadOnlyList<SubscriptionView> Previous,
    IReadOnlyList<SubscriptionView> Unassigned);

public sealed class WorktreeConnections(ReviewStore store, IPluginProjectContext projects, IGitWorktreeSummaryReader summaries,
    GitLabConnection connection, GitLabReader reader, DiscussionCodeContexts codeContexts)
{
    private static readonly JsonSerializerOptions Json = CommentsJson.Options;
    public async Task<WorktreeMrView> ReadAsync(Guid projectId, string directory, CancellationToken token)
    {
        var state = await PluginGit.Observe(projects, summaries, projectId, directory, token);
        var binding = Read(projectId, state.Directory);
        var projectSubscriptions = store.All().Where(item => item.ProjectId == projectId).ToDictionary(item => item.Id);
        var current = binding is not null && binding.Identity == Identity(state) && binding.Branch == state.Branch &&
            projectSubscriptions.TryGetValue(binding.SubscriptionId, out var connected) && connected.History.LastOrDefault()?.SourceBranch == ShortBranch(state.Branch);
        var assigned = All(projectId).SelectMany(item => item.Previous.Append(item.SubscriptionId)).ToHashSet();
        var subscription = binding is not null && projectSubscriptions.TryGetValue(binding.SubscriptionId, out var active) ? ReviewStore.View(active) : null;
        if (current && subscription is not null)
        {
            var checkedContexts = new Dictionary<DiscussionCodeContext, CodeContextView>();
            var workingFiles = new Dictionary<string, CodeText>(StringComparer.Ordinal);
            async Task<CodeContextView> Check(DiscussionCodeContext context)
            {
                if (checkedContexts.TryGetValue(context, out var found)) return found;
                var matches = PluginGit.Same(context.Directory, state.Directory) && context.WorktreeRevision == binding!.Revision &&
                    context.Binding == subscription.ReviewBinding && subscription.Snapshot!.Discussions.Any(item => item.Id == context.DiscussionId && item.Version == context.Version);
                bool? isCurrent;
                try { isCurrent = matches ? await codeContexts.IsCurrentAtAsync(context, state, workingFiles, token) : false; }
                catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException) { isCurrent = null; }
                var result = new CodeContextView(context, isCurrent, isCurrent == false
                    ? "Код, MR или привязка изменились после снимка. Перечитайте контекст перед новым решением."
                    : isCurrent is null ? context.Warning ?? "Локальная актуальность не подтверждена; неизвестное не считается сохранённым." : context.Warning);
                checkedContexts[context] = result; return result;
            }
            var observations = new Dictionary<string, CodeContextView>(StringComparer.Ordinal);
            foreach (var entry in subscription.CodeContexts) observations[entry.Key] = await Check(entry.Value.Snapshot);
            var jobs = new List<ReviewJobView>();
            var latest = subscription.Reviews.GroupBy(job => job.DiscussionId).Select(group => group.Last().Id).ToHashSet();
            foreach (var job in subscription.Reviews)
                jobs.Add(latest.Contains(job.Id) && job.CodeContext is { } captured ? job with { CodeContext = await Check(captured.Snapshot) } : job);
            var afterContexts = await PluginGit.Observe(projects, summaries, projectId, directory, token);
            if (afterContexts.Token != state.Token)
            {
                CodeContextView Changed(CodeContextView context) => context with { IsCurrent = false, Warning = "Git изменился во время чтения. Перечитайте контекст." };
                observations = observations.ToDictionary(pair => pair.Key, pair => Changed(pair.Value), StringComparer.Ordinal);
                jobs = jobs.Select(job => job.CodeContext is null ? job : job with { CodeContext = Changed(job.CodeContext) }).ToList();
            }
            subscription = subscription with { CodeContexts = observations, Reviews = jobs };
        }
        return new(state.Directory, ShortBranch(state.Branch), state.Head, state.Token, binding?.Revision ?? "none", current,
            binding is not null && !current ? "Привязка больше не совпадает с рабочей копией, её веткой или source-веткой MR. Прежний MR сохранён как история; подключите собственный MR явно." :
            state.Branch is null ? "Detached HEAD: для собственного MR нужна именованная ветка." : null,
            subscription,
            (binding?.Previous ?? []).Where(projectSubscriptions.ContainsKey).Select(id => ReviewStore.View(projectSubscriptions[id])).ToArray(),
            projectSubscriptions.Values.Where(item => !assigned.Contains(item.Id)).Select(ReviewStore.View).ToArray());
    }
    public async Task<SubscriptionView> ConnectAsync(Guid projectId, SubscribeRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Directory)) throw new ArgumentException("Подключайте собственный MR из открытого worktree.");
        var state = await PluginGit.Observe(projects, summaries, projectId, request.Directory, token);
        if (state.Branch is null) throw new InvalidOperationException("В Detached HEAD собственный MR не подключается. Выберите именованную ветку.");
        if (state.Token != request.ExpectedWorktreeToken) throw new InvalidOperationException("Worktree изменился. Перечитайте состояние перед подключением MR.");
        var file = FileFor(projectId, state.Directory);
        using var lease = Lease(file);
        var old = Read(projectId, state.Directory);
        DemandRevision(old, request.ExpectedWorktreeRevision);
        var access = await connection.CaptureAsync(projectId, token);
        var address = access.Address(request.MergeRequestUrl);
        async Task DemandDiscovery()
        {
            if (request.Discovery is not { } discovery) return;
            await connection.DemandRevisionAsync(projectId, discovery.ConnectionRevision, token);
            if (old is not null || discovery.ProjectId <= 0 || discovery.Projects is null || !discovery.Projects.Contains(address.Project, StringComparer.Ordinal) ||
                !(await GitLabRemotes.RemoteProjects(state.Directory, access, token)).SequenceEqual(discovery.Projects))
                throw new InvalidOperationException("Привязка или remote изменились после поиска. Автоподключение отменено; перечитайте состояние.");
        }
        await DemandDiscovery();
        if (old is not null && old.Identity == Identity(state) && old.Branch == state.Branch)
        {
            var existing = store.Read(projectId, old.SubscriptionId);
            if (existing.Url == address.Url && existing.History.LastOrDefault()?.SourceBranch == ShortBranch(state.Branch)) return ReviewStore.View(existing);
        }
        var snapshot = await reader.ReadAsync(projectId, address.Url, token, request.Discovery?.ProjectId);
        if (snapshot.SourceBranch != ShortBranch(state.Branch)) throw new InvalidOperationException("Source-ветка MR не совпадает с веткой worktree. Родительский или чужой MR не назначается собственным.");
        var after = await PluginGit.Observe(projects, summaries, projectId, state.Directory, token);
        if (after.Token != state.Token || Identity(after) != Identity(state)) throw new InvalidOperationException("Worktree изменился во время чтения MR. Привязка не сохранена.");
        await connection.DemandRevisionAsync(projectId, access.Revision, token);
        await DemandDiscovery();
        var subscription = await store.AddAsync(projectId, address.Url, snapshot, token);
        subscription = await store.ChangeAsync(projectId, subscription.Id, current => store.Merge(current, snapshot), token);
        var previous = old is null ? Array.Empty<Guid>() : old.Previous.Append(old.SubscriptionId).Where(id => id != subscription.Id).Distinct().ToArray();
        var binding = old is not null && old.Identity == Identity(state) && old.Branch == state.Branch && old.SubscriptionId == subscription.Id
            ? old : new(state.Directory, Identity(state), state.Branch, subscription.Id, Guid.NewGuid().ToString("N"), previous);
        await Write(file, binding, token);
        return ReviewStore.View(subscription);
    }
    public async Task<string> DemandCurrentAsync(Guid projectId, Guid subscriptionId, string? directory, string? revision, CancellationToken token)
        => (await DemandObservationAsync(projectId, subscriptionId, directory, revision, token)).Directory;
    internal async Task<GitObservation> DemandObservationAsync(Guid projectId, Guid subscriptionId, string? directory, string? revision, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Запускайте review из worktree с подключённым собственным MR.");
        var state = await PluginGit.Observe(projects, summaries, projectId, directory, token);
        var binding = Read(projectId, state.Directory); DemandRevision(binding, revision);
        if (binding is null || binding.SubscriptionId != subscriptionId || binding.Identity != Identity(state) || binding.Branch != state.Branch ||
            store.Read(projectId, subscriptionId).History.LastOrDefault()?.SourceBranch != ShortBranch(state.Branch))
            throw new ReviewGuardException("Собственный MR или ветка worktree изменились. Прежнее review не запускается для другой рабочей копии.");
        return state;
    }
    // Queueing saves an intent only. Heavy Git/remote validation is mandatory in
    // the background before any session create/input, not in the click request.
    internal string DemandBoundIntent(Guid projectId, Guid subscriptionId, string? directory, string? revision)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory)) throw new ArgumentException("Нужен исходный worktree.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var binding = Read(projectId, path); DemandRevision(binding, revision);
        if (binding?.SubscriptionId != subscriptionId) throw new InvalidOperationException("Привязка собственного MR изменилась. Перечитайте карточку.");
        return path;
    }
    private string Folder(Guid projectId) => Path.Combine(store.Root, "worktrees", projectId.ToString("N"));
    private string FileFor(Guid projectId, string directory) => Path.Combine(Folder(projectId), PluginGit.Digest(OperatingSystem.IsWindows() ? PluginGit.Address(directory).ToUpperInvariant() : PluginGit.Address(directory)) + ".json");
    private WorktreeMrBinding? Read(Guid projectId, string directory)
    {
        try
        {
            var value = JsonSerializer.Deserialize<WorktreeMrBinding>(ReviewStore.ReadSnapshot(FileFor(projectId, directory), 65536, "История привязок worktree слишком велика; данные не обрезаны."), Json)
                ?? throw new IOException("Пустая привязка MR worktree.");
            if (!PluginGit.Same(value.Directory, directory) || !Guid.TryParseExact(value.Revision, "N", out _) || value.Previous is null) throw new IOException("Некорректная привязка MR worktree.");
            return value;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (JsonException) { throw new IOException("Привязка MR worktree повреждена; автоматическая перезапись запрещена."); }
    }
    internal IReadOnlyList<WorktreeMrBinding> All(Guid projectId)
    {
        var folder = Folder(projectId); PluginGit.DemandPlain(folder); if (!Directory.Exists(folder)) return [];
        string[] files = []; ReviewStore.WithSnapshotLock(Path.Combine(folder, ".index"), () => files = Directory.GetFiles(folder, "*.json"));
        return files.Select(file => JsonSerializer.Deserialize<WorktreeMrBinding>(ReviewStore.ReadSnapshot(file, 65536, "Привязка MR worktree слишком велика."), Json)
            ?? throw new IOException("Пустая привязка MR worktree.")).ToArray();
    }
    private static FileStream Lease(string file)
    {
        PluginGit.DemandPlain(file); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try { return new(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Привязка этого worktree уже меняется. Перечитайте состояние после завершения."); }
    }
    private static async Task Write(string file, WorktreeMrBinding value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > 65536) throw new InvalidOperationException("История привязок worktree слишком велика; прежние данные не удалены.");
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await stream.WriteAsync(bytes, token); stream.Flush(true); }
            ReviewStore.PublishSnapshot(temporary, file);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static void DemandRevision(WorktreeMrBinding? binding, string? expected)
    {
        if ((binding?.Revision ?? "none") != expected) throw new InvalidOperationException("Привязка MR изменена в другой вкладке. Перечитайте состояние.");
    }
    private static string? ShortBranch(string? branch) => branch?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? branch[11..] : branch;
    private static string Identity(GitObservation state)
    {
        var value = state.Common + "\0" + state.GitDirectory + "\0" + Directory.GetCreationTimeUtc(state.GitDirectory).Ticks;
        return PluginGit.Digest(OperatingSystem.IsWindows() ? value.ToUpperInvariant() : value);
    }
}
