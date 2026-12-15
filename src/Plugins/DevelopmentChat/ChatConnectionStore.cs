using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace TodoGraph.DevelopmentChatPlugin;

internal sealed record ChatConnection(string Directory, Guid? LinkId, string Revision);
internal sealed record SaveChatConnection(string Directory, Guid LinkId, string ExpectedRevision);

// Only the selected public SessionManagement link is a plugin preference. Native
// sessions, messages, permissions and delivery journals remain with their owners.
internal sealed class ChatConnectionStore(IConfiguration configuration) : IDisposable
{
    private readonly SemaphoreSlim snapshots = new(1, 1);
    public void Dispose() => snapshots.Dispose();
    private string Root => Path.Combine(configuration["Plugins:DataDirectory"] ?? throw new InvalidOperationException("Не настроен каталог данных плагинов. Восстановите настройку host; подключение не потеряно."), "development-chat", "connections");
    internal ChatConnection Read(Guid project, string directory) => Locked(project, directory, file => Load(file, directory));
    internal ChatConnection Save(Guid project, SaveChatConnection request) => Locked(project, request.Directory, file =>
    {
        var old = Load(file, request.Directory);
        if (old.LinkId == request.LinkId) return old; // Lost response: no duplicate selection or native mutation.
        if (old.Revision != request.ExpectedRevision) throw new InvalidOperationException("Подключение изменено в другой вкладке. Перечитайте настройку перед новым выбором; введённый ID сохранён.");
        if (request.LinkId == Guid.Empty) throw new ArgumentException("Нужна проверенная ссылка чата.");
        var value = new ChatConnection(Normalize(request.Directory), request.LinkId, Guid.NewGuid().ToString("N"));
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, value, ExternalChatJson.Default.ChatConnection); stream.Flush(true); }
            Plain(file); File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return value;
    });
    private T Locked<T>(Guid project, string directory, Func<string, T> action)
    {
        if (project == Guid.Empty || string.IsNullOrWhiteSpace(directory) || directory.Length > 4096 || !Path.IsPathFullyQualified(directory)) throw new ArgumentException("Нужны проект и абсолютный каталог worktree.");
        // No unbounded queue and no per-request limiter: one short snapshot per
        // generation, with a cross-generation/process lock for atomic replacement.
        if (!snapshots.Wait(0)) throw new InvalidOperationException("Настройка подключения сейчас читается или сохраняется. Повторите чтение; ввод сохранён.");
        try
        {
            var address = Normalize(directory); if (OperatingSystem.IsWindows()) address = address.ToUpperInvariant();
            var folder = Path.Combine(Root, project.ToString("N")); Plain(folder); Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address))) + ".json");
            var lockName = "TodoGraph.DevelopmentChat." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? file.ToUpperInvariant() : file)));
            using var mutex = new Mutex(false, lockName); var acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(2)); } catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new InvalidOperationException("Не удалось получить доступ к настройке подключения. Повторите чтение; прежний выбор сохранён.");
                Plain(file); return action(file);
            }
            finally { if (acquired) mutex.ReleaseMutex(); }
        }
        catch (UnauthorizedAccessException error) { throw new InvalidOperationException("Нет доступа к каталогу настройки подключения TodoGraph. Восстановите права host на его каталог данных и повторите чтение; новый чат не создаётся.", error); }
        catch (IOException error) { throw new InvalidOperationException("Не удалось прочитать или сохранить настройку подключения TodoGraph. Проверьте доступность каталога данных и диска, затем повторите чтение. Подключение не заменено пустым результатом.", error); }
        finally { snapshots.Release(); }
    }
    private static ChatConnection Load(string file, string directory)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 16384) throw new InvalidOperationException("Настройка подключения слишком велика; неполные данные не используются.");
            var value = JsonSerializer.Deserialize(stream, ExternalChatJson.Default.ChatConnection);
            if (value is null || value.LinkId is null || value.LinkId == Guid.Empty || !Guid.TryParseExact(value.Revision, "N", out _) || !Same(value.Directory, directory)) throw new InvalidOperationException("Настройка подключения повреждена. Исходные данные сохранены; восстановите их перед продолжением.");
            return value;
        }
        catch (FileNotFoundException) { return new(Normalize(directory), null, "none"); }
        catch (JsonException error) { throw new InvalidOperationException("Настройка подключения повреждена; она не заменена новым пустым чатом.", error); }
    }
    internal static bool Same(string a, string b) => Path.IsPathFullyQualified(a) && Path.IsPathFullyQualified(b) && string.Equals(Normalize(a), Normalize(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static string Normalize(string directory) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    private static void Plain(string path)
    {
        for (string? item = Path.GetFullPath(path); item is not null; item = Path.GetDirectoryName(item))
            if ((File.Exists(item) || Directory.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Каталог настроек содержит symlink/junction. Восстановите обычный каталог данных; обход не выполняется.");
    }
}
