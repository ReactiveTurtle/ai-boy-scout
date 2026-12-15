using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TodoGraph.Api.Materials;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed record TaskAnalysisSlice(int FileId, Guid SnapshotId, string Path, string SourceSha256,
    string ProjectionSha256, int Offset, int End, int TotalCharacters);

/// <summary>One bounded cache, never the entire task. Original archives remain authoritative and immutable.</summary>
public sealed class TaskAnalysisProjection(MaterialSnapshotStore store)
{
    private (long Analysis, Guid Snapshot, string Path, string Hash, int Version, string Text, string ProjectionHash)? cached;
    private readonly SemaphoreSlim gate = new(1);

    public async Task<(string Text, string Hash)> ReadAsync(TaskAnalysisRecord analysis, TaskAnalysisFileRecord file, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var snapshot = await store.GetAsync(analysis.ProjectId, analysis.TaskId, file.SnapshotId, token)
                ?? throw new InvalidDataException("Снимок анализа недоступен.");
            if (snapshot.Files.SingleOrDefault(x => x.Path == file.Path)?.Sha256 != file.Sha256)
                throw new InvalidDataException("Редакция источника анализа изменилась.");
            if (cached is { } hit && hit.Analysis == analysis.Id && hit.Snapshot == file.SnapshotId && hit.Path == file.Path && hit.Hash == file.Sha256 && hit.Version == analysis.ProjectionVersion)
                return (hit.Text, hit.ProjectionHash);
            var derivedPath = DerivedPath(analysis, file);
            if (analysis.ProjectionVersion >= 2 && file.ProjectionSha256 != null && File.Exists(derivedPath))
            {
                var prepared = await File.ReadAllTextAsync(derivedPath, token);
                if (Hash(prepared) != file.ProjectionSha256 || prepared.Length != file.ProjectionCharacters)
                    throw new InvalidDataException("Подготовленная очередь повреждена. Покрытие не переносится на изменённые данные.");
                cached = (analysis.Id, file.SnapshotId, file.Path, file.Sha256, analysis.ProjectionVersion, prepared, file.ProjectionSha256);
                return (prepared, file.ProjectionSha256);
            }
            if (analysis.ProjectionVersion >= 3) throw new InvalidDataException("Общая очередь недоступна; сначала восстановите весь закреплённый набор, а не отдельный файл.");
            var bytes = await store.ReadFileAsync(snapshot, file.Path, token) ?? throw new InvalidDataException("Источник анализа отсутствует.");
            var text = new UTF8Encoding(false, true).GetString(bytes);
            // Full JSON projection, not a selection of known sections: retain every field and array entry.
            // Raw SSE and unsupported/non-JSON text remain lossless text; never treat unsupported schema as empty.
            if (analysis.ProjectionVersion >= 2) text = TaskAnalysisCompactProjection.Build(text, file.Path.EndsWith(".json", StringComparison.Ordinal));
            else if (file.Path.EndsWith(".json", StringComparison.Ordinal))
            {
                try { using var json = JsonDocument.Parse(text); text = TaskAnalysisEntries.Project(json.RootElement); }
                catch (JsonException) { /* Preserve malformed JSON as original evidence. */ }
            }
            var hash = Hash(text);
            if (file.ProjectionSha256 != null && (file.ProjectionSha256 != hash || file.ProjectionCharacters != text.Length))
                throw new InvalidDataException("Версия подготовленной очереди изменилась; прежние смещения нельзя переиспользовать.");
            if (analysis.ProjectionVersion >= 2)
            {
                await WriteDerivedAsync(derivedPath, text, token);
            }
            cached = (analysis.Id, file.SnapshotId, file.Path, file.Sha256, analysis.ProjectionVersion, text, hash);
            return (text, hash);
        }
        finally { gate.Release(); }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public async Task PrepareSharedAsync(TaskAnalysisRecord analysis, TaskAnalysisFileRecord[] files, CancellationToken token)
    {
        if (analysis.ProjectionVersion != 3) throw new InvalidDataException("Неподдерживаемая версия общей очереди.");
        await gate.WaitAsync(token);
        try
        {
            if (files.All(file => file.ProjectionSha256 != null && File.Exists(DerivedPath(analysis, file)))) return;
            var shared = new TaskAnalysisSharedProjection();
            foreach (var file in files.OrderBy(file => file.FileId))
            {
                token.ThrowIfCancellationRequested();
                var snapshot = await store.GetAsync(analysis.ProjectId, analysis.TaskId, file.SnapshotId, token)
                    ?? throw new InvalidDataException("Снимок общей очереди недоступен.");
                if (snapshot.Files.SingleOrDefault(item => item.Path == file.Path)?.Sha256 != file.Sha256)
                    throw new InvalidDataException("Редакция закреплённого файла изменилась.");
                var bytes = await store.ReadFileAsync(snapshot, file.Path, token) ?? throw new InvalidDataException("Источник общей очереди отсутствует.");
                var original = new UTF8Encoding(false, true).GetString(bytes);
                var text = shared.Add(file, TaskAnalysisCompactProjection.Build(original, file.Path.EndsWith(".json", StringComparison.Ordinal)));
                var hash = Hash(text);
                if (file.ProjectionSha256 != null && (file.ProjectionSha256 != hash || file.ProjectionCharacters != text.Length))
                    throw new InvalidDataException("Общая очередь изменилась; прежние смещения не переносятся.");
                await WriteDerivedAsync(DerivedPath(analysis, file), text, token);
                file.ProjectionSha256 = hash; file.ProjectionCharacters = text.Length;
            }
            cached = null;
        }
        finally { gate.Release(); }
    }

    private string DerivedPath(TaskAnalysisRecord analysis, TaskAnalysisFileRecord file) => Path.Combine(Path.GetDirectoryName(store.Root)!,
        "analysis-projections", analysis.Id.ToString(), $"v{analysis.ProjectionVersion}-{file.FileId}-{file.Sha256}.jsonl");

    private static async Task WriteDerivedAsync(string path, string text, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try { await File.WriteAllTextAsync(temporary, text, new UTF8Encoding(false), token); File.Move(temporary, path, overwrite: true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task VerifyCompletionAsync(TaskAnalysisRecord analysis, TaskAnalysisFileRecord file, CancellationToken token)
    {
        var snapshot = await store.GetAsync(analysis.ProjectId, analysis.TaskId, file.SnapshotId, token)
            ?? throw new InvalidDataException("Снимок анализа отсутствует.");
        if (snapshot.Files.SingleOrDefault(x => x.Path == file.Path)?.Sha256 != file.Sha256 ||
            await store.ReadFileAsync(snapshot, file.Path, token) is null)
            throw new InvalidDataException("Исходный файл изменился до завершения его разбора.");
    }
}
