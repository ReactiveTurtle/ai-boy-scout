using System.Security.Cryptography;
using System.Text.Json;
using TodoGraph.Domain.Processes;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

/// <summary>One-time, copy-only import of this owner's legacy conversations. No Git writes or execution.</summary>
internal static class WorkshopHistoryImport
{
    private const string ReceiptName = "history-import.receipt";
    private static readonly SemaphoreSlim serial = new(1, 1);
    private static int admitted;
    private sealed record Receipt(int Version, Guid ProjectId, string LegacyDirectory, DateTimeOffset ImportedAt, int Chats, int Images);

    internal static async Task<string> EnsureAsync(string dataRoot, Guid projectId, string repository, CancellationToken token)
    {
        var parent = Path.Combine(dataRoot, "workshop-chats");
        var target = Path.Combine(parent, projectId.ToString("N"));
        PluginGit.DemandPlain(target);
        if (Complete(target, projectId)) return target;
        // A shared bound covers all scoped API/worker consumers, not one semaphore per request.
        if (Interlocked.Increment(ref admitted) > 32)
        {
            Interlocked.Decrement(ref admitted);
            throw new InvalidOperationException("Очередь переноса старой истории заполнена. Обновите список позже; данные не изменены.");
        }
        try
        {
            await serial.WaitAsync(token);
            try
            {
                PluginGit.DemandPlain(target);
                if (Complete(target, projectId)) return target;
                Directory.CreateDirectory(parent);
                var lockPath = Path.Combine(parent, projectId.ToString("N") + ".import.lock"); PluginGit.DemandPlain(lockPath);
                using var lease = Lock(lockPath);
                if (Complete(target, projectId)) return target;
                if (Directory.Exists(target)) throw new IOException("Папка истории есть без завершённой квитанции переноса. Сохраните её и восстановите исходный перенос; автоматическая перезапись отключена.");
                var root = PluginGit.Address(repository); PluginGit.DemandPlain(root);
                if (!Directory.Exists(root)) throw new IOException("Старая история ещё не перенесена: каталог источника недоступен: " + root + ". Восстановите доступ и обновите список; отсутствие чатов не подтверждено.");
                string common;
                try { common = PluginGit.Address(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token)); }
                catch (InvalidOperationException error)
                { throw new IOException("Старая история ещё не перенесена: Git-источник недоступен: " + root + ". Восстановите доступ и обновите список; отсутствие чатов не подтверждено.", error); }
                var source = PluginGit.DataDirectory(common, "plugin-workshop/" + projectId.ToString("N")); PluginGit.DemandPlain(source);
                await CopyAsync(source, target, root, common, projectId, token);
                return target;
            }
            finally { serial.Release(); }
        }
        finally { Interlocked.Decrement(ref admitted); }
    }

    private static bool Complete(string target, Guid projectId)
    {
        var path = Path.Combine(target, ReceiptName); PluginGit.DemandPlain(path);
        if (!File.Exists(path)) return false;
        if (new FileInfo(path).Length > 16384) throw new IOException("Квитанция переноса истории повреждена.");
        var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(path), WorkshopStore.Json);
        if (receipt is not { Version: 1 } || receipt.ProjectId != projectId || receipt.Chats is < 0 or > 200 || receipt.Images < 0)
            throw new IOException("Квитанция переноса относится к другой истории или повреждена.");
        return true;
    }

    private static FileStream Lock(string path)
    {
        try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new IOException("История переносится другим процессом. Обновите список после завершения; новый перенос не запущен."); }
    }

    private static async Task CopyAsync(string source, string target, string root, string common, Guid projectId, CancellationToken token)
    {
        var files = Files(source);
        if (files.Length > 200) throw new IOException("В старом источнике больше 200 чатов; история не обрезана и не перенесена частично.");
        var stage = target + ".import-" + Guid.NewGuid().ToString("N"); PluginGit.DemandPlain(stage);
        Directory.CreateDirectory(stage);
        var leases = new List<FileStream>(); var images = 0;
        try
        {
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var chat)) throw new IOException("Неверное имя файла старой истории; перенос остановлен.");
                var lockPath = Path.Combine(source, chat.ToString("N") + ".lock"); PluginGit.DemandPlain(lockPath);
                leases.Add(Lock(lockPath)); // Same per-chat fence as the old writer; no source files are overwritten.
                var record = WorkshopStore.Read(file);
                WorkshopStore.DemandIdentity(record, projectId, chat);
                if (!PluginGit.Same(record.Workshop.Directory, root)) throw new IOException("Старая история относится к другому каталогу; автоматическое объединение отключено.");
                var bytes = await File.ReadAllBytesAsync(file, token);
                var exact = JsonSerializer.Deserialize<WorkshopRecord>(bytes, WorkshopStore.Json) ?? throw new IOException("Пустая история.");
                if (JsonSerializer.Serialize(exact, WorkshopStore.Json) != JsonSerializer.Serialize(record, WorkshopStore.Json)) throw new IOException("История изменилась во время переноса.");
                await CopyBytes(Path.Combine(stage, chat.ToString("N") + ".json"), bytes, token);
                foreach (var turn in record.Turns)
                {
                    var metadata = turn.Input.Images ?? [];
                    if (metadata.Length > 20 || metadata.Sum(image => (long)image.Bytes) > 25 * 1024 * 1024) throw new IOException("Сохранённые вложения превышают границы сообщения; перенос остановлен.");
                    for (var index = 0; index < metadata.Length; index++)
                    {
                        var relative = Path.Combine("images", chat.ToString("N"), turn.Input.RequestId.ToString("N"), index + ".image");
                        var imagePath = Path.Combine(source, relative); PluginGit.DemandPlain(imagePath);
                        var expected = metadata[index];
                        if (expected.Bytes is <= 0 or > ArtifactImage.MaxBytes || !File.Exists(imagePath) || new FileInfo(imagePath).Length != expected.Bytes)
                            throw new IOException("Исходное изображение старой истории недоступно; неполный перенос не опубликован.");
                        var image = await File.ReadAllBytesAsync(imagePath, token);
                        if (image.Length != expected.Bytes || Convert.ToHexString(SHA256.HashData(image)) != expected.Sha256)
                            throw new IOException("Изображение старой истории не совпадает с сохранённым SHA256; перенос не опубликован.");
                        await CopyBytes(Path.Combine(stage, relative), image, token); images++;
                    }
                }
            }
            if (!Files(source).SequenceEqual(files, StringComparer.Ordinal)) throw new IOException("Список старых чатов изменился во время переноса; повторите после завершения записи.");
            if (!PluginGit.Same(common, await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token)))
                throw new IOException("Git-источник изменился во время переноса; история не опубликована.");
            var receipt = new Receipt(1, projectId, source, DateTimeOffset.UtcNow, files.Length, images);
            await CopyBytes(Path.Combine(stage, ReceiptName), JsonSerializer.SerializeToUtf8Bytes(receipt, WorkshopStore.Json), token);
            token.ThrowIfCancellationRequested(); PluginGit.DemandPlain(target);
            Directory.Move(stage, target); // Atomic publication on this data volume, including images and completion receipt.
        }
        finally
        {
            foreach (var lease in leases) lease.Dispose();
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); // Only this call's private uncommitted staging directory.
        }
    }

    private static string[] Files(string source)
    {
        PluginGit.DemandPlain(source);
        // Directory.Exists also returns false for access failures. Those must not
        // become an authoritative empty-history import.
        try
        {
            if ((File.GetAttributes(source) & FileAttributes.Directory) == 0) throw new IOException("Вместо каталога старой истории найден файл.");
            return Directory.GetFiles(source, "*.json").Order(StringComparer.Ordinal).ToArray();
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    private static async Task CopyBytes(string path, byte[] bytes, CancellationToken token)
    {
        PluginGit.DemandPlain(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { await stream.WriteAsync(bytes, token); await stream.FlushAsync(token); stream.Flush(true); }
        if (!SHA256.HashData(await File.ReadAllBytesAsync(path, token)).SequenceEqual(SHA256.HashData(bytes)))
            throw new IOException("Проверка копии истории не пройдена; перенос не опубликован.");
    }
}
