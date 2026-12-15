using System.Security.Cryptography;
using TodoGraph.Domain.Processes;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

// Bytes stay outside the bounded conversation JSON; only validated metadata is pinned in the turn.
internal static class WorkshopImages
{
    internal static WorkshopImage[] Describe(IReadOnlyList<InboxImage> files)
    {
        if (files.Count > 20) throw new ArgumentException("Не больше 20 изображений в сообщении.");
        long total = 0;
        return files.Select(file => {
            var bytes = file.Image.ReadValidated(); total += bytes.Length;
            if (total > 25 * 1024 * 1024) throw new ArgumentException("Не больше 25 МБ изображений в сообщении.");
            return new WorkshopImage(file.Name, file.Image.ContentType, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        }).ToArray();
    }
    internal static bool Same(WorkshopMessage left, WorkshopMessage right) => left.RequestId == right.RequestId &&
        left.Text == right.Text && left.Model == right.Model && left.Variant == right.Variant &&
        (left.Images ?? []).SequenceEqual(right.Images ?? []);

    internal static async Task SaveAsync(WorkshopStore store, Guid project, Guid chat, WorkshopMessage input,
        IReadOnlyList<InboxImage> files, CancellationToken token)
    {
        if (files.Count == 0) return;
        var directory = await store.ImagesDirectoryAsync(project, chat, input.RequestId, token);
        Directory.CreateDirectory(directory);
        for (var index = 0; index < files.Count; index++)
        {
            var file = Path.Combine(directory, index + ".image"); PluginGit.DemandPlain(file);
            if (File.Exists(file))
            {
                _ = await ReadFile(file, input.Images![index], token); continue;
            }
            var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, files[index].Image.ReadValidated(), token);
                File.Move(temporary, file);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    internal static async Task<InboxImage[]> ReadAsync(WorkshopStore store, Guid project, Guid chat,
        WorkshopMessage input, CancellationToken token)
    {
        var metadata = input.Images ?? [];
        var files = new List<InboxImage>();
        for (var index = 0; index < metadata.Length; index++)
            files.Add(await ReadImageAsync(store, project, chat, input, index, token));
        return files.ToArray();
    }
    internal static async Task<InboxImage> ReadImageAsync(WorkshopStore store, Guid project, Guid chat, WorkshopMessage input, int index, CancellationToken token)
    {
        var directory = await store.ImagesDirectoryAsync(project, chat, input.RequestId, token);
        var metadata = input.Images![index];
        return new(metadata.Name, ArtifactImage.FromBytes(await ReadFile(Path.Combine(directory, index + ".image"), metadata, token)));
    }
    private static async Task<byte[]> ReadFile(string path, WorkshopImage expected, CancellationToken token)
    {
        PluginGit.DemandPlain(path);
        if (!File.Exists(path) || new FileInfo(path).Length != expected.Bytes || expected.Bytes is <= 0 or > ArtifactImage.MaxBytes)
            throw new IOException("Исходное изображение мастерской недоступно. Восстановите файл; повтор не создаёт новое поручение.");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != expected.Sha256)
            throw new InvalidOperationException("Содержимое сохранённого изображения изменено. Отправка не повторена.");
        return bytes;
    }
}
