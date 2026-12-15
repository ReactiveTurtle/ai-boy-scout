using System.Text.Json;
using System.Text.RegularExpressions;

namespace TodoGraph.Plugins.Host;

/// <summary>Read-only proof for the standard Exclusive offline updater, never a publisher.</summary>
public static class PluginRestartRecovery
{
    public static int Run(string[] args)
    {
        try
        {
            var session = Environment.GetEnvironmentVariable("BOY_SCOUT_UPDATE_SESSION");
            if (string.IsNullOrWhiteSpace(session) || Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION") != session ||
                Environment.GetEnvironmentVariable("BOY_SCOUT_UPDATE_MODE") != "Exclusive")
                throw new InvalidOperationException("Restart repair proof requires the standard Exclusive update -> verification wrapper.");
            if (args is not [var catalog, var id, var operation, var expected, var original, var next] ||
                !Guid.TryParse(operation, out var operationId) || operationId == Guid.Empty)
                throw new ArgumentException("Expected catalog, plugin ID, recovered operation UUID, exact old version, original package, new package.");
            Validate(catalog, id, operationId, expected, original, next);
            Console.WriteLine($"Verified addressed offline restart repair for {id} from {expected}, recovered operation {operationId:D}. No files changed or DLL loaded.");
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or JsonException or UnauthorizedAccessException)
        { Console.Error.WriteLine("Restart repair refused: " + error.Message); return 1; }
    }

    internal static void Validate(string catalog, string id, Guid operation, string expectedVersion, string original, string next)
    {
        if (!Regex.IsMatch(id, "^[a-z][a-z0-9-]{1,63}$") || operation == Guid.Empty) throw new ArgumentException("Invalid restart repair identity.");
        catalog = Path.GetFullPath(catalog).TrimEnd(Path.DirectorySeparatorChar);
        var store = PluginUpdateStartupFence.StoreFor(catalog);
        var transaction = PluginPackageTransaction.Open(catalog, store, id, operation);
        if (transaction.Journal.PreviousVersion != expectedVersion) throw new InvalidOperationException("Restart repair expected version changed.");
        var receipts = Path.Combine(store + ".requests", id); PluginCatalog.DemandPlain(receipts);
        var files = Directory.EnumerateFiles(receipts, "*.json").Take(4097).ToArray();
        if (files.Length > 4096) throw new InvalidDataException("Too many maintenance receipts for restart repair.");
        PluginMaintenanceReceipt? addressed = null;
        foreach (var file in files)
        {
            PluginCatalog.DemandPlain(file);
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 65536) throw new InvalidDataException("Oversized maintenance receipt.");
            var receipt = JsonSerializer.Deserialize<PluginMaintenanceReceipt>(stream, PluginMaintenanceProtocol.Json) ?? throw new InvalidDataException("Empty maintenance receipt.");
            var request = receipt.Request ?? throw new InvalidDataException("Missing maintenance receipt request.");
            if (receipt.Format != 1 || request.PluginId != id || request.Catalog != catalog ||
                Path.GetFileName(file) != request.OperationId.ToString("N") + ".json")
                throw new InvalidDataException("Maintenance receipt identity changed.");
            if (receipt.State is not ("Succeeded" or "Recovered" or "Failed" or "Interrupted"))
                throw new InvalidOperationException("Another maintenance operation is pending; restart repair cannot race it.");
            if (request.OperationId == operation) addressed = receipt;
        }
        if (addressed is not { State: "Recovered", Request.Action: "Update" } ||
            addressed.Request.ExpectedVersion != expectedVersion || addressed.Request.PreviousHash != transaction.Journal.PreviousPackageHash ||
            addressed.Request.PackageHash != transaction.Journal.NextPackageHash)
            throw new InvalidDataException("The addressed recovered update receipt was not confirmed.");
        if (PluginUpdateStartupFence.Read(catalog).Any(fence => fence.Id == id))
            throw new InvalidOperationException("A nonterminal package journal still fences this plugin; recover it first.");
        PluginRetirementStartupFence.DemandClear(catalog, id, transaction.Installed);
        transaction.DemandRecoveredRestart(original, next);
    }
}
