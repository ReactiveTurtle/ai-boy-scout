using System.Text.Json;
using System.Text.RegularExpressions;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Application.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

public sealed class WorkshopStore(IPluginProjectContext projects, IGitWorktreeSummaryReader summaries, IProjectRepository repository, TodoGraphDbContext db)
{
    private readonly Dictionary<Guid, string> dataDirectories = [];
    private IReadOnlyDictionary<Guid, string>? repositoryDirectories;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    internal async Task<string> RepositoryForDisplayAsync(Guid projectId, CancellationToken token)
    {
        // ListAsync reads projects only; RepositoryAsync also loads task/image collections needed by execution.
        repositoryDirectories ??= (await repository.ListAsync(token)).ToDictionary(project => project.Id, project => project.FullPath);
        return repositoryDirectories.TryGetValue(projectId, out var root) ? root : throw new KeyNotFoundException();
    }
    public async Task<string> MainAsync(Guid projectId, CancellationToken token)
    {
        var root = PluginGit.Address(await projects.RepositoryAsync(projectId, token)); PluginGit.DemandPlain(root);
        var state = await summaries.ReadAsync(root, token);
        var main = state.Worktrees.SingleOrDefault(item => item.IsMainWorktree && PluginGit.Same(item.Path, root));
        if (main is not { Exists: true, Prunable: false, Locked: false } || main.Summary.State != "Ready")
            throw new InvalidOperationException("Мастерская использует только доступную основную копию зарегистрированного репозитория. Другой каталог не подставлен.");
        return root;
    }
    private async Task<string> DataAsync(Guid projectId, CancellationToken token)
    {
        if (dataDirectories.TryGetValue(projectId, out var saved)) return saved;
        var root = await RepositoryForDisplayAsync(projectId, token);
        var path = await WorkshopHistoryImport.EnsureAsync(WorkshopVerification.DataRoot(db), projectId, root, token);
        dataDirectories.Add(projectId, path); return path;
    }
    public async Task<IReadOnlyList<WorkshopInfo>> ListAsync(Guid projectId, CancellationToken token)
        => (await ListRecordsAsync(projectId, token)).Select(item => item.Workshop).ToArray();
    public async Task<IReadOnlyList<WorkshopRecord>> ListRecordsAsync(Guid projectId, CancellationToken token)
    {
        var path = await DataAsync(projectId, token); if (!Directory.Exists(path)) return [];
        var files = Directory.GetFiles(path, "*.json"); if (files.Length > 200) throw new InvalidOperationException("Больше 200 работ мастерской; список не обрезан.");
        var records = new List<WorkshopRecord>();
        foreach (var file in files)
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id)) throw new IOException("Неверное имя файла истории мастерской.");
            var record = Read(file); DemandIdentity(record, projectId, id); records.Add(record);
        }
        return records.OrderByDescending(item => item.Workshop.CreatedAt).ToArray();
    }
    public async Task<WorkshopRecord> GetAsync(Guid projectId, Guid id, CancellationToken token)
    {
        var value = await ReadForDisplayAsync(projectId, id, token);
        if (!PluginGit.Same(value.Workshop.Directory, await MainAsync(projectId, token))) throw new KeyNotFoundException();
        return value;
    }
    internal async Task<WorkshopRecord> ReadForDisplayAsync(Guid projectId, Guid id, CancellationToken token)
    {
        var value = Read(Path.Combine(await DataAsync(projectId, token), id.ToString("N") + ".json"));
        DemandIdentity(value, projectId, id); return value;
    }
    internal static void DemandIdentity(WorkshopRecord value, Guid projectId, Guid id)
    {
        if (value.Workshop.Id != id || value.Workshop.ProjectId != projectId) throw new KeyNotFoundException();
        _ = PluginGit.Address(value.Workshop.Directory); // Historical directory is not current execution authority.
    }
    public async Task<WorkshopRecord> CreateAsync(Guid projectId, CreateWorkshop input, CancellationToken token)
    {
        Validate(input); var root = await MainAsync(projectId, token); var path = await DataAsync(projectId, token);
        Directory.CreateDirectory(path); using var lease = Lease(path, input.RequestId);
        var file = Path.Combine(path, input.RequestId.ToString("N") + ".json");
        if (File.Exists(file))
        {
            var saved = Read(file); if (saved.Workshop.Definition != input) throw new InvalidOperationException("RequestId уже связан с другим описанием плагина."); return saved;
        }
        if (Directory.GetFiles(path, "*.json").Length >= 200) throw new ArgumentException("Достигнут лимит 200 работ мастерской в проекте. Существующая история сохранена.");
        var target = input.Mode == "Auto" ? root : Child(root, input.PluginPath);
        if (input.Mode == "New" && (Directory.Exists(target) || File.Exists(target))) throw new InvalidOperationException("Для нового плагина выберите ещё не существующую папку. Существующие исходники не перезаписываются.");
        if (input.Mode == "Change")
        {
            var manifest = Path.Combine(target, "plugin.json"); PluginGit.DemandPlain(manifest);
            if (!File.Exists(manifest) || new FileInfo(manifest).Length > 65536) throw new ArgumentException("Нужен существующий небольшой plugin.json выбранного пакета.");
            var parsed = JsonSerializer.Deserialize<PluginManifest>(await File.ReadAllTextAsync(manifest, token), Json);
            if (parsed?.Id != input.PluginId || parsed.ApiVersion != 1) throw new ArgumentException("ID/ABI выбранного плагина не совпадает с заданием.");
        }
        var record = new WorkshopRecord(new(input.RequestId, projectId, root, input, DateTimeOffset.UtcNow), []);
        await Write(file, record, token); return record;
    }
    internal async Task<IDisposable> EnterAsync(Guid projectId, Guid id, CancellationToken token) => Lease(await DataAsync(projectId, token), id);
    internal async Task<string> ImagesDirectoryAsync(Guid projectId, Guid id, Guid request, CancellationToken token)
    {
        var path = Path.Combine(await DataAsync(projectId, token), "images", id.ToString("N"), request.ToString("N"));
        PluginGit.DemandPlain(path); return path;
    }
    public async Task SelectOwnerAsync(Guid projectId, Guid id, string ownerId, CancellationToken token)
    {
        using var lease = await EnterAsync(projectId, id, token); var record = await ReadForDisplayAsync(projectId, id, token);
        if (!record.TargetOwnerIds.Contains(ownerId)) await SaveAsync(record with { TargetOwnerIds = [.. record.TargetOwnerIds, ownerId] }, token);
    }
    internal async Task SaveAsync(WorkshopRecord record, CancellationToken token) =>
        await Write(Path.Combine(await DataAsync(record.Workshop.ProjectId, token), record.Workshop.Id.ToString("N") + ".json"), record, token);
    internal static WorkshopRecord Read(string file)
    {
        PluginGit.DemandPlain(file); if (!File.Exists(file)) throw new KeyNotFoundException();
        if (new FileInfo(file).Length > 2 * 1024 * 1024) throw new InvalidOperationException("История работы больше 2 МиБ; она не обрезана.");
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<WorkshopRecord>(stream, Json) ?? throw new InvalidOperationException("История мастерской повреждена.");
    }
    private static async Task Write(string file, WorkshopRecord value, CancellationToken token)
    {
        PluginGit.DemandPlain(file); var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await JsonSerializer.SerializeAsync(stream, value, Json, token); await stream.FlushAsync(token); stream.Flush(true); }
            if (new FileInfo(temporary).Length > 2 * 1024 * 1024)
                throw new WorkshopNotAdmittedException("Хранилище этого чата достигло защитного размера 2 МиБ. Изменение истории не сохранено; прежний файл не заменён. Сохраните текст из поля ввода; если отправка уже получила квитанцию, сверьте её с исходным RequestId, не повторяйте под новым ID. Для продолжения требуется отдельно поддержанное расширение хранения host, не обрезка истории.");
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static IDisposable Lease(string path, Guid id)
    {
        PluginGit.DemandPlain(path);
        try { return new FileStream(Path.Combine(path, id.ToString("N") + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Эта работа мастерской уже обрабатывается. Сверьте исходный запрос, не создавайте новый."); }
    }
    internal static string Child(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains('\\') || relative.Length > 240 ||
            relative.Split('/').Any(part => !Regex.IsMatch(part, "^[a-zA-Z0-9_][a-zA-Z0-9_.-]*$") || part is "." or ".." || part.EndsWith('.')) ||
            relative.Split('/').Any(part => part.Equals(".git", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Нужен относительный путь папки плагина без .., .git, junction или абсолютного пути.");
        var path = Path.GetFullPath(Path.Combine(root, relative)); PluginGit.DemandPlain(path); return path;
    }
    private static void Validate(CreateWorkshop input)
    {
        if (input is { Mode: "Auto", Target: "Auto" or "AutoSelect" or "TodoGraph" or "Project", PluginPath: "", PluginId: "", Description: "", Name: "Новый чат" } && input.RequestId != Guid.Empty) return;
        if (input.RequestId == Guid.Empty || input.Target is not ("TodoGraph" or "Project") || input.Mode is not ("New" or "Change") ||
            string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 200 || input.Name != input.Name.Trim() || input.Name.Any(char.IsControl) || string.IsNullOrWhiteSpace(input.Description) || input.Description.Length > 4000 ||
            !Regex.IsMatch(input.PluginId ?? "", "^[a-z][a-z0-9-]{1,63}$")) throw new ArgumentException("Укажите назначение, новый/существующий пакет, правильный ID, понятное название и содержательное описание.");
    }
}
