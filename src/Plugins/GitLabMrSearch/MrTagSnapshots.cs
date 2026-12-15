using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

// Uses the legacy owner-local project key and envelope. Called under MrTagCache's snapshot gate.
// Retains one project snapshot in memory, up to 64 project files of 32 MiB each on disk,
// and one owner-specific 32 MiB staging file. No eviction or startup scan.
internal sealed class MrTagSnapshots(IConfiguration configuration)
{
    private const int MaxBytes = 32 * 1024 * 1024, MaxProjects = 64;
    private readonly string root = DataRoot(configuration);
    private (Guid Project, JsonObject Document)? cached;

    public (JsonObject? Document, string? Error) Read(Guid project, string repository)
    {
        try { return (ForRepository(Load(project), repository), null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException or FormatException)
        { return (null, "Не удалось прочитать сохранённые статусы MR. Исходный снимок оставлен без изменений."); }
    }

    public void Save(Guid project, string repository, JsonObject row)
    {
        var old = ForRepository(Load(project), repository);
        var rows = old?["snapshot"]?["rows"]?.DeepClone().AsArray() ?? new JsonArray();
        var path = row["path"]!.GetValue<string>();
        var branch = row["branch"]!.GetValue<string>();
        for (var index = rows.Count - 1; index >= 0; index--)
        {
            var previous = rows[index]!.AsObject();
            if (previous["branch"]!.GetValue<string>() == branch && PluginGit.Same(previous["path"]!.GetValue<string>(), path))
                rows.RemoveAt(index);
        }
        rows.Add(row);
        var document = new JsonObject
        {
            ["projectId"] = project.ToString(), ["repository"] = repository, ["directory"] = "", ["part"] = "catalog",
            ["snapshot"] = new JsonObject { ["rows"] = rows }, ["updatedAt"] = row["observedAt"]!.DeepClone(), ["error"] = null
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, SearchJson.Default.JsonObject);
        if (bytes.Length > MaxBytes) throw new InvalidOperationException("Снимок MR превышает 32 МиБ; прежний результат сохранён.");

        var file = FileFor(project);
        var temporary = Path.Combine(root, ".mr-tag-write.tmp");
        DemandPlain(root);
        Directory.CreateDirectory(root);
        DemandPlain(file);
        if (!File.Exists(file) && Directory.EnumerateFiles(root, "*.json").Where(IsProjectFile).Take(MaxProjects).Count() == MaxProjects)
            throw new InvalidOperationException("Достигнут лимит 64 снимков MR; существующие результаты сохранены.");
        DemandPlain(temporary);
        // The fixed owner-only temporary name bounds space even across interrupted writes.
        // Delete the stale stage before CreateNew, never truncate an existing path or link.
        File.Delete(temporary);
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            DemandPlain(temporary);
            DemandPlain(file);
            File.Move(temporary, file, overwrite: true);
            created = false;
            cached = (project, document);
        }
        finally { if (created) File.Delete(temporary); }
    }

    private JsonObject? Load(Guid project)
    {
        if (cached is { } entry && entry.Project == project) return entry.Document;
        var file = FileFor(project);
        DemandPlain(file);
        if (!File.Exists(file)) return null;
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var length = stream.Length;
        if (length > MaxBytes) throw new IOException("Снимок превышает 32 МиБ.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("Снимок изменился во время чтения.");
        var document = JsonNode.Parse(bytes)?.AsObject() ?? throw new IOException("Повреждён снимок MR.");
        if (!Guid.TryParse(document["projectId"]?.GetValue<string>(), out var owner) || owner != project || document["directory"]?.GetValue<string>() != "" ||
            document["part"]?.GetValue<string>() != "catalog" || document["repository"]?.GetValue<string>() is not { } repository ||
            repository != PluginGit.Address(repository)) throw new IOException("Адрес сохранённого снимка не подтверждён.");
        if (document["snapshot"] is { } snapshot)
        {
            if (snapshot["rows"] is not JsonArray rows) throw new IOException("Повреждены строки сохранённого снимка MR.");
            foreach (var item in rows)
                if (item is not JsonObject row || row["path"]?.GetValue<string>() is not { } path || path != PluginGit.Address(path) ||
                    row["branch"]?.GetValue<string>() is not { Length: > 0 }) throw new IOException("Повреждён адрес строки MR.");
        }
        cached = (project, document);
        return document;
    }

    private static JsonObject? ForRepository(JsonObject? document, string repository) =>
        document is not null && PluginGit.Same(repository, document["repository"]!.GetValue<string>()) ? document : null;

    private string FileFor(Guid project) => Path.Combine(root, PluginGit.Digest(project + "\n\ncatalog") + ".json");

    private static bool IsProjectFile(string file) => Path.GetFileNameWithoutExtension(file) is { Length: 64 } name && name.All(Uri.IsHexDigit);

    private static void DemandPlain(string path)
    {
        // Unlike File.Exists, GetAttributes can identify a dangling symlink on its own name.
        PluginGit.DemandPlain(Path.GetDirectoryName(path)!);
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Снимок MR через junction/symlink отключён.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static string DataRoot(IConfiguration configuration)
    {
        var db = Environment.GetEnvironmentVariable("TODO_GRAPH_DB");
        var data = string.IsNullOrWhiteSpace(db)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2")
            : Path.GetDirectoryName(Path.GetFullPath(db))!;
        var root = Path.GetFullPath(Path.Combine(configuration["BackgroundReadCache:DataDirectory"] ?? configuration["Plugins:DataDirectory"] ??
            Path.Combine(data, "plugins"), "gitlab-mr-search", "read-snapshots"));
        var replaceable = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)) + Path.DirectorySeparatorChar;
        if ((root + Path.DirectorySeparatorChar).StartsWith(replaceable, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("Снимки MR должны храниться вне каталога приложения/пакета.");
        return root;
    }
}
