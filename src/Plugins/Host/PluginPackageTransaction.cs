using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

internal enum PluginUpdatePhase
{
    Preparing, Prepared, Ready, MovePreviousIntent, PreviousMoved, MoveNextIntent, Published,
    ExecutionPossible, Completed, RestoreIntent, Restored, Abandoned
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PluginUpdateJournal(int Format, Guid OperationId, string Catalog, string Id, string PreviousVersion,
    string Version, PluginUpdatePhase Phase, string PreviousPackageHash, string NextPackageHash,
    string BindingHash, string? OriginalHash = null, string? DeploymentHash = null);

// Trusted host implementation only. The integrating host must own per-ID + shared deployment locks,
// and stop/collect the generation before CaptureQuiescedData. Not a plugin SDK or public updater yet.
internal sealed class PluginPackageTransaction
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<PluginUpdatePhase>(allowIntegerValues: false) }
    };
    private readonly string plugins;
    private readonly string store;
    internal string CatalogDirectory => plugins;
    internal string StoreDirectory => store;
    internal string DirectoryPath { get; }
    internal string JournalPath => Path.Combine(DirectoryPath, "update-state.json");
    internal string Installed => Path.Combine(plugins, Journal.Id);
    internal string Previous => Path.Combine(DirectoryPath, "previous-package");
    internal string Next => Path.Combine(DirectoryPath, "next-package");
    internal string Deployment => Path.Combine(DirectoryPath, "deployment");
    internal string Backup => Path.Combine(DirectoryPath, "previous-installed");
    internal string Replaced => Path.Combine(DirectoryPath, "replaced-package");
    internal PluginUpdateJournal Journal { get; private set; }

    private PluginPackageTransaction(string pluginDirectory, string store, PluginUpdateJournal journal)
    {
        plugins = PlainRoot(pluginDirectory); var root = PlainRoot(store); this.store = root;
        if (Within(plugins, root) || Within(root, plugins) ||
            !string.Equals(Path.GetPathRoot(plugins), Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Transaction store must be outside the plugin catalog on the same volume.");
        if (!string.Equals(journal.Catalog, plugins, StringComparison.OrdinalIgnoreCase) ||
            journal.Id is null || !Regex.IsMatch(journal.Id, "^[a-z][a-z0-9-]{1,63}$") || journal.OperationId == Guid.Empty || journal.Format != 1 ||
            !Version.TryParse(journal.PreviousVersion, out var before) || !Version.TryParse(journal.Version, out var after) || after <= before ||
            !Enum.IsDefined(journal.Phase) || !Hash(journal.PreviousPackageHash) || !Hash(journal.NextPackageHash) || !Hash(journal.BindingHash))
            throw new InvalidDataException("Invalid update journal identity or contract.");
        if (journal.Phase is not (PluginUpdatePhase.Preparing or PluginUpdatePhase.Prepared or PluginUpdatePhase.Abandoned) &&
            (!Hash(journal.OriginalHash) || !Hash(journal.DeploymentHash))) throw new InvalidDataException("Missing publication fingerprints.");
        DirectoryPath = Path.Combine(root, journal.Id, journal.OperationId.ToString("N"));
        PluginCatalog.DemandPlain(DirectoryPath); Journal = journal;
    }

    internal static PluginPackageTransaction Prepare(string plugins, string store, Guid operationId, string id,
        string expectedVersion, string originalPackage, string nextPackage)
    {
        var previousTree = PluginPackageTree.Read(originalPackage); var nextTree = PluginPackageTree.Read(nextPackage);
        foreach (var tree in new[] { previousTree, nextTree })
        {
            if (Within(PlainRoot(plugins), tree.Root) || Within(PlainRoot(store), tree.Root) || Within(tree.Root, PlainRoot(store)))
                throw new InvalidDataException("Source packages must be original external directories, not installed/transaction data.");
            if (tree.Entries.Any(item => item.Path.Equals(PluginInstallation.FileName, StringComparison.OrdinalIgnoreCase) || item.Path.Equals("disabled", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Source packages cannot supply host ownership or disabled metadata.");
        }
        var previous = Manifest(previousTree.Root); var next = Manifest(nextTree.Root);
        if (previous.Id != id || previous.Version != expectedVersion || !Compatible(previous, next))
            throw new InvalidDataException("Update requires the expected original isolated-v1 version and a newer compatible package of the same ID/ABI/assembly/dependencies/UI contributions.");
        var installed = Path.Combine(plugins, id);
        DemandBaseline(previousTree, installed);
        var binding = Binding(installed);
        var journal = new PluginUpdateJournal(1, operationId, PlainRoot(plugins), id, previous.Version, next.Version, PluginUpdatePhase.Preparing,
            previousTree.Fingerprint, nextTree.Fingerprint, binding);
        var transaction = new PluginPackageTransaction(plugins, store, journal);
        if (Directory.Exists(transaction.DirectoryPath) || File.Exists(transaction.DirectoryPath))
            throw new InvalidOperationException("Operation already exists; read its original journal instead of repeating it.");
        Directory.CreateDirectory(transaction.DirectoryPath); transaction.Save(PluginUpdatePhase.Preparing);
        previousTree.CopyTo(transaction.Previous); nextTree.CopyTo(transaction.Next);
        if (JsonSerializer.Serialize(Manifest(transaction.Previous), Json) != JsonSerializer.Serialize(previous, Json) ||
            JsonSerializer.Serialize(Manifest(transaction.Next), Json) != JsonSerializer.Serialize(next, Json))
            throw new IOException("Source manifest changed during preparation; installed files were not touched.");
        transaction.Save(PluginUpdatePhase.Prepared); return transaction;
    }

    internal static PluginPackageTransaction Open(string plugins, string store, string id, Guid operationId)
    {
        if (!Regex.IsMatch(id, "^[a-z][a-z0-9-]{1,63}$") || operationId == Guid.Empty) throw new ArgumentException("Invalid operation identity.");
        var file = Path.Combine(PlainRoot(store), id, operationId.ToString("N"), "update-state.json"); PluginCatalog.DemandPlain(file);
        // Readers keep the opened immutable version while the publisher atomically replaces its path.
        // Without FileShare.Delete, Status/startup inspection could make File.Replace fail on Windows.
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 65536) throw new InvalidDataException("Oversized update journal.");
        var journal = JsonSerializer.Deserialize<PluginUpdateJournal>(stream, Json) ?? throw new InvalidDataException("Empty journal.");
        if (journal.Id != id || journal.OperationId != operationId) throw new InvalidDataException("Journal belongs to a different operation.");
        return new(plugins, store, journal);
    }

    internal void CaptureQuiescedData()
    {
        DemandPhase(PluginUpdatePhase.Prepared);
        Demand(Previous, Journal.PreviousPackageHash); Demand(Next, Journal.NextPackageHash);
        var baseline = PluginPackageTree.Read(Previous); var installed = PluginPackageTree.Read(Installed);
        DemandBaseline(baseline, Installed);
        if (Binding(Installed) != Journal.BindingHash) throw new IOException("Ownership/disabled changed; no files were replaced.");
        var managed = baseline.Entries.Where(item => item.Sha256 is not null).Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var next = PluginPackageTree.Read(Next); var newNames = next.Entries.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in installed.Entries.Where(item => item.Sha256 is not null && !managed.Contains(item.Path)))
            if (newNames.Contains(entry.Path) || newNames.Any(name => name.StartsWith(entry.Path + "/", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("New code collides with preserved data: " + entry.Path);
        next.CopyTo(Deployment);
        foreach (var entry in installed.Entries)
        {
            var target = Path.Combine(Deployment, entry.Path);
            if (entry.Sha256 is null) Directory.CreateDirectory(target);
            else if (!managed.Contains(entry.Path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = new FileStream(Path.Combine(Installed, entry.Path), FileMode.Open, FileAccess.Read, FileShare.Read);
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output); output.Flush(flushToDisk: true);
            }
        }
        Demand(Installed, installed.Fingerprint);
        Journal = Journal with { OriginalHash = installed.Fingerprint, DeploymentHash = PluginPackageTree.Read(Deployment).Fingerprint };
        Save(PluginUpdatePhase.Ready);
    }

    internal void DemandPrepared()
    {
        DemandPhase(PluginUpdatePhase.Prepared);
        Demand(Previous, Journal.PreviousPackageHash); Demand(Next, Journal.NextPackageHash);
        DemandBaseline(PluginPackageTree.Read(Previous), Installed);
        if (Binding(Installed) != Journal.BindingHash) throw new IOException("Ownership/disabled changed; maintenance was not started.");
    }

    internal void DemandRecoveredRestart(string originalPackage, string nextPackage)
    {
        // Narrow offline repair: no prior publication or possible new execution.
        DemandPhase(PluginUpdatePhase.Abandoned);
        if (Journal.OriginalHash is not null || Journal.DeploymentHash is not null)
            throw new InvalidOperationException("Restart repair requires an abandoned pre-publication operation.");
        var original = PluginPackageTree.Read(originalPackage);
        var next = PluginPackageTree.Read(nextPackage);
        foreach (var source in new[] { original, next })
            if (Within(plugins, source.Root) || Within(store, source.Root) || Within(source.Root, store))
                throw new InvalidDataException("Restart repair requires original external package sources.");
        if (original.Fingerprint != Journal.PreviousPackageHash)
            throw new IOException("Restart repair original fingerprint changed.");
        Demand(Previous, Journal.PreviousPackageHash);
        DemandBaseline(original, Installed);
        if (Binding(Installed) != Journal.BindingHash) throw new IOException("Restart repair ownership/disabled changed.");
        var before = Manifest(original.Root); var after = Manifest(next.Root);
        if (before.Id != Journal.Id || before.Version != Journal.PreviousVersion || !Compatible(before, after))
            throw new InvalidDataException("Restart repair requires a newer compatible isolated package of the same ID and contract.");
    }

    internal void MovePrevious()
    {
        DemandPhase(PluginUpdatePhase.Ready); Demand(Installed, Journal.OriginalHash); Demand(Deployment, Journal.DeploymentHash);
        DemandAbsent(Backup); Save(PluginUpdatePhase.MovePreviousIntent);
        Directory.Move(Installed, Backup); Save(PluginUpdatePhase.PreviousMoved);
    }

    internal void Publish()
    {
        DemandPhase(PluginUpdatePhase.PreviousMoved); Demand(Backup, Journal.OriginalHash); Demand(Deployment, Journal.DeploymentHash);
        DemandAbsent(Installed); Save(PluginUpdatePhase.MoveNextIntent);
        Directory.Move(Deployment, Installed); Save(PluginUpdatePhase.Published);
    }

    internal void MarkExecutionPossible()
    {
        DemandPhase(PluginUpdatePhase.Published); Demand(Installed, Journal.DeploymentHash); Demand(Backup, Journal.OriginalHash);
        Save(PluginUpdatePhase.ExecutionPossible); // Must precede loading/constructing the new DLL, not just StartAsync.
    }

    internal void Complete() { DemandPhase(PluginUpdatePhase.ExecutionPossible); Save(PluginUpdatePhase.Completed); }

    internal void AbandonBeforePublication()
    {
        DemandCurrent();
        if (Journal.Phase is not (PluginUpdatePhase.Preparing or PluginUpdatePhase.Prepared))
            throw new InvalidOperationException("Publication may have started; use the original journal recovery instead of abandoning it.");
        if (Journal.Phase == PluginUpdatePhase.Prepared)
        { Demand(Previous, Journal.PreviousPackageHash); DemandBaseline(PluginPackageTree.Read(Previous), Installed); }
        if (Binding(Installed) != Journal.BindingHash || Manifest(Installed).Version != Journal.PreviousVersion)
            throw new IOException("Installed package identity/ownership changed; operation was not abandoned.");
        Save(PluginUpdatePhase.Abandoned); // No package files moved in either of these phases.
    }

    internal void RestoreBeforeExecution()
    {
        DemandCurrent();
        if (Journal.Phase is PluginUpdatePhase.ExecutionPossible or PluginUpdatePhase.Completed)
            throw new InvalidOperationException("New code may have changed external data. File fingerprints cannot authorize rollback; a separate data-compatible recovery is required.");
        if (Journal.OriginalHash is null) throw new InvalidOperationException("No publication was prepared; inspect/abandon the operation without changing installed files.");
        PluginCatalog.DemandPlain(Installed); PluginCatalog.DemandPlain(Backup); PluginCatalog.DemandPlain(Replaced);
        if (Directory.Exists(Installed) && PluginPackageTree.Read(Installed).Fingerprint == Journal.OriginalHash)
        { Save(PluginUpdatePhase.Restored); return; }
        Demand(Backup, Journal.OriginalHash);
        if (Directory.Exists(Installed))
        {
            Demand(Installed, Journal.DeploymentHash); DemandAbsent(Replaced);
        }
        else if (File.Exists(Installed)) throw new IOException("Installed address is occupied; recovery did not delete it.");
        Save(PluginUpdatePhase.RestoreIntent);
        if (Directory.Exists(Installed)) Directory.Move(Installed, Replaced);
        Directory.Move(Backup, Installed); Save(PluginUpdatePhase.Restored);
    }

    private void Save(PluginUpdatePhase phase)
    {
        PluginCatalog.DemandPlain(DirectoryPath); PluginCatalog.DemandPlain(JournalPath);
        var next = Journal with { Phase = phase }; var temporary = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        { JsonSerializer.Serialize(stream, next, Json); stream.Flush(flushToDisk: true); }
        if (File.Exists(JournalPath)) File.Replace(temporary, JournalPath, null); else File.Move(temporary, JournalPath);
        Journal = next;
    }

    private void DemandPhase(PluginUpdatePhase phase)
    {
        DemandCurrent();
        if (Journal.Phase != phase) throw new InvalidOperationException("Operation phase changed; read the journal, do not replay a mutation.");
    }
    private void DemandCurrent()
    { if (Journal != Open(plugins, store, Journal.Id, Journal.OperationId).Journal) throw new InvalidOperationException("Journal changed; reread the original operation before acting."); }
    private static void Demand(string path, string? expected)
    { if (!Hash(expected) || PluginPackageTree.Read(path).Fingerprint != expected) throw new IOException("Package/data fingerprint changed: " + path); }
    private static void DemandAbsent(string path)
    { PluginCatalog.DemandPlain(path); if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Transaction address is already occupied: " + path); }
    private static bool Hash(string? value) => value is not null && Regex.IsMatch(value, "^[A-F0-9]{64}$");
    private static string PlainRoot(string path)
    { var root = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); PluginCatalog.DemandPlain(root); return root; }
    private static bool Within(string root, string path) => string.Equals(root, path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static PluginManifest Manifest(string root)
    {
        var file = Path.Combine(root, "plugin.json"); PluginCatalog.DemandPlain(file);
        if (new FileInfo(file).Length > 65536) throw new InvalidDataException("Manifest is larger than 64 KiB.");
        var manifestJson = File.ReadAllText(file);
        PluginPublicApiDeclaration.ValidateManifest(manifestJson);
        var manifest = JsonSerializer.Deserialize<PluginManifest>(manifestJson, Json) ?? throw new InvalidDataException("Empty manifest.");
        IsolatedExports.Validate(manifest);
        if (!Regex.IsMatch(manifest.Id ?? "", "^[a-z][a-z0-9-]{1,63}$") || string.IsNullOrWhiteSpace(manifest.Name) ||
            !Version.TryParse(manifest.Version, out _) || manifest.ApiVersion != 1 || manifest.RuntimeMode != "isolated-v1" || string.IsNullOrWhiteSpace(manifest.Assembly))
            throw new InvalidDataException("A prepared backend isolated-v1 package is required; startup packages are not converted.");
        if (!File.Exists(PluginCatalog.PackageChild(root, manifest.Assembly))) throw new InvalidDataException("Missing backend DLL.");
        foreach (var ui in manifest.Contributions ?? [])
            if (!File.Exists(PluginCatalog.PackageChild(root, ui.Entry))) throw new InvalidDataException("Missing UI contribution.");
        return manifest;
    }
    private static bool Compatible(PluginManifest before, PluginManifest after) => before.Id == after.Id && before.Assembly == after.Assembly &&
        Version.Parse(after.Version) > Version.Parse(before.Version) && (before.Dependencies ?? []).SequenceEqual(after.Dependencies ?? []) &&
        before.Exports.SequenceEqual(after.Exports) && ApplicationLaunchCommandContracts.Same(before.LaunchCommands, after.LaunchCommands) &&
        PluginUiSlots.SameContributions(before.Contributions, after.Contributions);
    private static void DemandBaseline(PluginPackageTree previous, string installed)
    {
        var actual = PluginPackageTree.Read(installed).Entries.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in previous.Entries.Where(item => item.Sha256 is not null))
            if (!actual.TryGetValue(entry.Path, out var found) || found != entry)
                throw new IOException("Installed managed file differs from original previous package: " + entry.Path);
    }
    private static string Binding(string installed)
    {
        var metadata = Path.Combine(installed, PluginInstallation.FileName);
        if (!File.Exists(metadata)) throw new InvalidDataException("Explicit host installation metadata is required.");
        _ = PluginInstallation.Read(installed);
        var entries = PluginPackageTree.Read(installed).Entries.Where(item => item.Path is PluginInstallation.FileName or "disabled").ToArray();
        if (entries.Any(item => item.Sha256 is null)) throw new InvalidDataException("Host metadata must be plain files.");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entries)));
    }
}
