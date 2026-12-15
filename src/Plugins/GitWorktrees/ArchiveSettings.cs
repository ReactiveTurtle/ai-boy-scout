using System.Text.Json;
using System.Text.Json.Serialization;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ArchiveSettingsValue(int ArchiveRetentionDays, string Revision);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveArchiveSettings(int ArchiveRetentionDays, string ExpectedRevision);

// Plugin-owned preference. Saving it neither deletes an archive nor changes a
// queued removal's permissions. Future archives must pin their own expiry date.
public sealed class ArchiveSettings(RemovalQueueStore store)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = WorktreeJsonContext.Default };
    private string FileName => Path.Combine(store.DataDirectory, "archive-settings.json");
    public ArchiveSettingsValue Read()
    {
        PluginGit.DemandPlain(FileName);
        try
        {
            using var stream = new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 4096) throw new IOException("Настройки архивов слишком велики; они не используются.");
            var value = JsonSerializer.Deserialize<ArchiveSettingsValue>(stream, Json);
            if (value is null || value.ArchiveRetentionDays is < 1 or > 3650 || !Guid.TryParseExact(value.Revision, "N", out _))
                throw new IOException("Настройки архивов повреждены. Исходный файл сохранён; требуется восстановление.");
            return value;
        }
        catch (FileNotFoundException) { return new(30, "default"); }
        catch (JsonException error) { throw new IOException("Настройки архивов повреждены. Исходный файл сохранён; требуется восстановление.", error); }
    }
    public async Task<ArchiveSettingsValue> Save(SaveArchiveSettings request, CancellationToken token)
    {
        if (request.ArchiveRetentionDays is < 1 or > 3650) throw new ArgumentException("Укажите целое число дней от 1 до 3650.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(10));
        FileStream? lease = null;
        while (lease is null)
        {
            deadline.Token.ThrowIfCancellationRequested();
            try { lease = store.Lease("archive-settings.lock"); }
            catch (IOException) { await Task.Delay(30, deadline.Token); }
        }
        using (lease)
        {
            if (Read().Revision != request.ExpectedRevision) throw new InvalidOperationException("Настройка уже изменена. Перечитайте сохранённое значение перед новой попыткой; введённое число не потеряно.");
            var value = new ArchiveSettingsValue(request.ArchiveRetentionDays, Guid.NewGuid().ToString("N"));
            var temporary = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { await JsonSerializer.SerializeAsync(stream, value, Json, token); await stream.FlushAsync(token); stream.Flush(true); }
                PluginGit.DemandPlain(FileName); File.Move(temporary, FileName, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return value;
        }
    }
}
