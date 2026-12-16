using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using ModuleContracts.Plugins;

namespace TodoGraph.Wishes;

// Reads only the existing owner's public CLI. Never OpenCode CLI, queue files or another plugin's database.
public sealed class QueueReader : IDisposable
{
    private readonly ConcurrencyLimiter limiter = new(new() { PermitLimit = 1, QueueLimit = 16, QueueProcessingOrder = QueueProcessingOrder.OldestFirst });
    private readonly Dictionary<string, (DateTimeOffset At, string Body)> cache = new(StringComparer.Ordinal);
    public async Task<JsonObject> ReadAsync(string root, int limit, int offset, string? status, int id, CancellationToken token)
    {
        if (limit is < 1 or > 100 || offset is < 0 or > 100000 || id < 0 || status is not (null or "" or "new" or "active" or "waiting" or "review" or "done"))
            throw new ArgumentException("Укажите допустимую страницу и статус очереди.");
        var key = $"{root}:{limit}:{offset}:{status}:{id}";
        using var admission = await limiter.AcquireAsync(1, token);
        if (!admission.IsAcquired) throw new InvalidOperationException("Очередь чтения заполнена. Повторите обновление этой области.");
        if (cache.TryGetValue(key, out var saved) && saved.At > DateTimeOffset.UtcNow.AddSeconds(-3)) return JsonNode.Parse(saved.Body)!.AsObject();
        var script = Path.Combine(root, "scripts", "wishes.ps1");
        if (!File.Exists(script)) throw new InvalidOperationException("В проекте нет подключённого CLI пожеланий scripts/wishes.ps1. Подключите плагин к проекту-владельцу очереди.");
        for (string? path = script; path is not null; path = Path.GetDirectoryName(path))
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Путь CLI содержит ссылку. Нужен обычный путь к подключённому проекту.");
        var info = new ProcessStartInfo("pwsh.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script, "status", "-Json", "-Limit", limit.ToString(), "-Offset", offset.ToString(), "-Id", id.ToString() }) info.ArgumentList.Add(argument);
        if (!string.IsNullOrEmpty(status)) { info.ArgumentList.Add("-Status"); info.ArgumentList.Add(status); }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var process = Process.Start(info) ?? throw new IOException("Не запущен клиент чтения очереди.");
        try
        {
            var output = ReadBounded(process.StandardOutput, deadline.Token); var error = ReadBounded(process.StandardError, deadline.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(deadline.Token));
            if (process.ExitCode != 0) throw new IOException("CLI очереди не подтвердил чтение. Проверьте scripts/wishes.ps1 status -Json; прежние данные сохранены.");
            var value = JsonNode.Parse(await output)?.AsObject() ?? throw new IOException("CLI вернул пустой ответ.");
            if (value["contract"]?.GetValue<string>() != "wish-queue-status-v1" || value["tasks"] is not JsonArray) throw new IOException("Версия CLI очереди не поддерживается. Обновите скрипты владельца; сессии не затронуты.");
            if (cache.Count >= 32) cache.Clear();
            cache[key] = (DateTimeOffset.UtcNow, value.ToJsonString());
            return value;
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: false); await process.WaitForExitAsync(CancellationToken.None); }
        }
    }
    private static async Task<string> ReadBounded(StreamReader reader, CancellationToken token)
    {
        var text = new StringBuilder(); var buffer = new char[4096]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        { if (text.Length + count > 524288) throw new IOException("Ответ очереди слишком большой. Запросите меньшую страницу."); text.Append(buffer, 0, count); }
        return text.ToString();
    }
    public void Dispose() => limiter.Dispose();
}
