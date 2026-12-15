using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TodoGraph.Plugins.Host;

internal sealed record PluginUpdateFence(string Id, Guid? OperationId, string Message, bool Verified = false);

internal static class PluginUpdateStartupFence
{
    internal static string StoreFor(string pluginDirectory)
    {
        var plugins = Path.GetFullPath(pluginDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var parent = Path.GetDirectoryName(plugins) ?? throw new ArgumentException("A plugin catalog directory is required.");
        // Sibling of the application directory, not inside replaceable DLL/plugin directories.
        var durableParent = Path.GetDirectoryName(parent) ?? parent;
        var identity = OperatingSystem.IsWindows() ? plugins.ToUpperInvariant() : plugins;
        return Path.Combine(durableParent, ".todograph-plugin-updates", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
    }

    internal static IReadOnlyList<PluginUpdateFence> Read(string pluginDirectory)
    {
        var store = StoreFor(pluginDirectory); PluginCatalog.DemandPlain(store);
        if (File.Exists(store)) throw new IOException("Plugin update store is occupied by a file: " + store);
        if (!Directory.Exists(store)) return [];
        var blocked = new List<PluginUpdateFence>();
        var owners = Directory.EnumerateFileSystemEntries(store).Take(4097).ToArray();
        if (owners.Length > 4096) throw new InvalidDataException("Plugin update store exceeds the bounded catalog limit; inspect " + store);
        foreach (var owner in owners)
        {
            var id = Path.GetFileName(owner);
            if (!Regex.IsMatch(id, "^[a-z][a-z0-9-]{1,63}$")) throw new InvalidDataException("Unknown identity in plugin update store: " + owner);
            try
            {
                PluginCatalog.DemandPlain(owner);
                if (!Directory.Exists(owner)) throw new IOException("Operation owner is not a directory.");
                var operations = Directory.EnumerateFileSystemEntries(owner).Take(4097).ToArray();
                if (operations.Length > 4096) throw new InvalidDataException("Too many retained operations; archive verified terminal journals explicitly.");
                foreach (var operation in operations)
                {
                    Guid? operationId = null;
                    try
                    {
                        PluginCatalog.DemandPlain(operation);
                        if (!Directory.Exists(operation) || !Guid.TryParseExact(Path.GetFileName(operation), "N", out var parsed) || parsed == Guid.Empty)
                            throw new InvalidDataException("Invalid operation directory.");
                        operationId = parsed;
                        var transaction = PluginPackageTransaction.Open(pluginDirectory, store, id, parsed);
                        if (transaction.Journal.Phase is PluginUpdatePhase.Completed or PluginUpdatePhase.Restored or PluginUpdatePhase.Abandoned) continue;
                        blocked.Add(new(id, parsed, $"Обновление {parsed:D} не завершено (фаза {transaction.Journal.Phase}). DLL не загружена. Сверьте журнал {transaction.JournalPath} и выполните адресное восстановление host/updater; автоматического повтора или отката нет.", Verified: true));
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
                    { blocked.Add(new(id, operationId, $"Журнал обновления не подтверждён: {operation}. {error.Message} DLL не загружена; восстановите исходный журнал, не удаляйте копии и не повторяйте обновление под новым ID.")); }
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { blocked.Add(new(id, null, $"Недоступен журнал обновлений {owner}: {error.Message} DLL не загружена; восстановите доступ к исходной операции.")); }
        }
        return blocked;
    }
}
