using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Plugins;

[assembly: InternalsVisibleTo("TodoGraph.Api")]
[assembly: InternalsVisibleTo("PluginImportSnapshotsSmoke")]
[assembly: InternalsVisibleTo("CommentReviewWorkflowSmoke")]
[assembly: InternalsVisibleTo("PluginWorkflowSmoke")]

namespace TodoGraph.Plugins.Host;

public static class PluginImportSnapshotRegistration
{
    public static IServiceCollection AddPluginImportSnapshots(this IServiceCollection services, string databasePath)
    {
        // Intentionally no root IPluginImportSnapshots registration: there is no ambient caller.
        services.TryAddSingleton(new PluginImportSnapshotStore(databasePath));
        return services;
    }

    public static IServiceCollection AddConfiguredPluginImportSnapshots(this IServiceCollection services)
    {
        // Catalog registration also serves owned hosts composed without AppHost. Missing
        // configuration fails explicitly; never fall back to the current user's real data.
        services.TryAddSingleton(provider => PluginImportSnapshotStore.FromConfiguration(provider.GetRequiredService<IConfiguration>()));
        return services;
    }
}

/// <summary>Trusted host-only storage seam. Not an SDK capability, HTTP endpoint or plugin import.</summary>
internal sealed class PluginImportSnapshotStore
{
    internal const long MaximumBytes = 256L * 1024 * 1024;
    internal const int MetadataBytes = 16 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    internal string Root { get; }
    internal PluginImportSnapshotStore(string databasePath)
    {
        Root = Path.Combine(ConfiguredDataRoot(databasePath), "plugin-imports");
        Plain(Root);
    }

    private PluginImportSnapshotStore(string root, bool explicitlyConfigured)
    {
        var configured = new DirectoryInfo(Path.GetFullPath(root));
        Root = explicitlyConfigured && configured.Exists ? configured.ResolveLinkTarget(true)?.FullName ?? configured.FullName : configured.FullName;
        Plain(Root);
    }

    internal static PluginImportSnapshotStore FromConfiguration(IConfiguration configuration, string? databasePath = null)
    {
        if (configuration["Plugins:ImportSnapshotsDirectory"] is { Length: > 0 } explicitRoot) return new(explicitRoot, explicitlyConfigured: true);
        if (databasePath is not null) return new(databasePath);
        if (configuration["Plugins:DataDirectory"] is { Length: > 0 } data)
            return new(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(data))!, "plugin-imports"), explicitlyConfigured: false);
        throw new InvalidOperationException("Host import snapshot root is not configured. Set Plugins:ImportSnapshotsDirectory from the actual host database parent; no user-data fallback is allowed.");
    }

    internal static string ConfiguredDataRoot(string databasePath)
    {
        // The operator-configured DB parent may intentionally be a junction. Resolve only
        // that approved root, never arbitrary package/import/source child symlinks.
        var configured = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        var canonical = configured.Exists ? configured.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? configured.FullName : configured.FullName;
        Plain(canonical);
        return canonical;
    }

    internal static void Literal(string value)
    {
        if (value is null || !Regex.IsMatch(value, "\\A[a-z][a-z0-9-]{1,63}\\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Import and recipient IDs must be safe literal identifiers.");
    }

    internal static void Plain(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            // GetAttributes also detects dangling links; absence alone is allowed for new storage.
            try { if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("Reparse paths are forbidden for import snapshots."); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static void Installation(string directory, string recipient, Guid? owner)
    {
        Literal(recipient); Plain(directory);
        var manifest = Path.Combine(directory, "plugin.json"); Plain(manifest);
        if (!File.Exists(manifest) || new FileInfo(manifest).Length > 65536) throw new InvalidDataException("Import recipient manifest is absent or oversized.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        if (document.RootElement.GetProperty("id").GetString() != recipient || PluginInstallation.Read(directory).ProjectId != owner)
            throw new UnauthorizedAccessException("Import recipient does not match the actual installation identity/owner.");
        if (File.Exists(Path.Combine(directory, "disabled"))) throw new UnauthorizedAccessException("Import recipient is disabled; data are retained.");
        // Do not require runtime Running: the importer must read during its own managed startup.
    }

    private string Location(string recipient, string importId)
    {
        Literal(recipient); Literal(importId);
        var path = Path.Combine(Root, recipient, importId); Plain(path); return path;
    }

    internal async Task<PluginImportSnapshotReceipt> AssignAsync(string recipient, Guid? owner, Guid? sourceOwner,
        Guid operationId, PluginImportSnapshot snapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (operationId == Guid.Empty || owner == Guid.Empty || sourceOwner == Guid.Empty) throw new ArgumentException("Non-empty operation/owner identity required.");
        if (owner != sourceOwner) throw new UnauthorizedAccessException("The archive owner must match the recipient; a global archive cannot be assigned to a project plugin.");
        var destination = Location(recipient, snapshot.ImportId);
        if (string.IsNullOrWhiteSpace(snapshot.SourceId) || snapshot.SourceId.Length > 1024 || snapshot.SourceId.Any(char.IsControl)) throw new InvalidDataException("Invalid archive source identity.");
        // Check size before allocating a second large byte buffer.
        var length = Utf8.GetByteCount(snapshot.Json);
        if (length > MaximumBytes) throw new InvalidDataException("Import snapshot exceeds 256 MiB; no truncated assignment is allowed.");
        var bytes = Utf8.GetBytes(snapshot.Json);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        if (snapshot.Sha256 != digest) throw new InvalidDataException("Import SHA256 does not match its UTF-8 payload.");
        var header = new Header(1, operationId, recipient, owner, snapshot.ImportId, snapshot.SourceId, digest, length);
        var metadata = JsonSerializer.SerializeToUtf8Bytes(header, Json);
        if (metadata.Length > MetadataBytes) throw new InvalidDataException("Import metadata exceeds its bound.");
        if (Directory.Exists(destination))
        {
            var previous = await HeaderAsync(destination, recipient, owner, snapshot.ImportId, token);
            if (previous != header) throw new InvalidOperationException("Immutable assignment/replay differs. Retain the original snapshot and operation receipt; do not reimport under a new ID.");
            await PayloadAsync(destination, previous, token); // Replay does not hide tampering.
            return Receipt(destination, previous);
        }
        var pending = destination + ".pending"; Plain(pending);
        if (File.Exists(destination) || File.Exists(pending) || Directory.Exists(pending)) throw new IOException("Unknown/partial import exists; retain it for addressed recovery. It was not overwritten.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!); Plain(destination);
        Directory.CreateDirectory(pending); Plain(pending);
        // CreateNew is the exclusive claim if concurrent callers raced at CreateDirectory.
        await DurableAsync(Path.Combine(pending, "receipt.json"), metadata, token);
        await DurableAsync(Path.Combine(pending, "snapshot.json"), bytes, token);
        Plain(destination); Plain(pending);
        Directory.Move(pending, destination); // Atomic immutable publication, same volume; no replace.
        return Receipt(destination, header);
    }

    internal async Task<PluginImportSnapshotInfo?> DescribeAsync(string recipient, Guid? owner, string importId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Location(recipient, importId);
        if (!Directory.Exists(path))
        {
            var pending = path + ".pending"; Plain(pending);
            if (File.Exists(path) || File.Exists(pending) || Directory.Exists(pending)) throw new IOException("Import assignment is partial/unknown, not an empty archive. Retain it for recovery.");
            return null;
        }
        var header = await HeaderAsync(path, recipient, owner, importId, token);
        return new(header.ImportId, header.SourceId, header.Sha256, header.Bytes);
    }

    internal async Task<PluginImportSnapshot> ReadAsync(string recipient, Guid? owner, string importId, CancellationToken token)
    {
        var path = Location(recipient, importId);
        if (await DescribeAsync(recipient, owner, importId, token) is null) throw new InvalidOperationException("No import snapshot was explicitly assigned. Run the approved updater import preparation; absence is not an empty archive.");
        var header = await HeaderAsync(path, recipient, owner, importId, token);
        return new(header.ImportId, header.SourceId, header.Sha256, await PayloadAsync(path, header, token));
    }

    private static async Task<Header> HeaderAsync(string directory, string recipient, Guid? owner, string importId, CancellationToken token)
    {
        Plain(directory);
        var file = Path.Combine(directory, "receipt.json");
        var bytes = await BoundedAsync(file, MetadataBytes, token);
        var header = JsonSerializer.Deserialize<Header>(bytes, Json) ?? throw new InvalidDataException("Missing import header.");
        if (header.Version != 1 || header.OperationId == Guid.Empty || header.RecipientId != recipient || header.OwnerProjectId != owner || header.ImportId != importId ||
            header.Bytes < 0 || header.Bytes > MaximumBytes || header.SourceId is null || header.SourceId.Length is < 1 or > 1024 || header.SourceId.Any(char.IsControl) ||
            header.Sha256 is null || !Regex.IsMatch(header.Sha256, "\\A[A-F0-9]{64}\\z"))
            throw new InvalidDataException("Import header identity, owner, digest or bound mismatch.");
        var payload = Path.Combine(directory, "snapshot.json"); Plain(payload);
        if (!File.Exists(payload) || new FileInfo(payload).Length != header.Bytes) throw new InvalidDataException("Import payload is missing or its size changed.");
        return header;
    }

    private static async Task<string> PayloadAsync(string directory, Header header, CancellationToken token)
    {
        var bytes = await BoundedAsync(Path.Combine(directory, "snapshot.json"), header.Bytes, token);
        if (bytes.LongLength != header.Bytes || Convert.ToHexString(SHA256.HashData(bytes)) != header.Sha256) throw new InvalidDataException("Import payload digest mismatch.");
        return Utf8.GetString(bytes); // Strict UTF-8, no replacement characters/BOM stripping.
    }
    private static async Task<byte[]> BoundedAsync(string file, long limit, CancellationToken token)
    {
        Plain(file);
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        if (input.Length > limit || input.Length > int.MaxValue) throw new InvalidDataException("Import file exceeds its declared bound.");
        var bytes = new byte[(int)input.Length]; await input.ReadExactlyAsync(bytes, token);
        if (input.ReadByte() != -1) throw new InvalidDataException("Import file changed while reading.");
        return bytes;
    }
    private static async Task DurableAsync(string file, byte[] bytes, CancellationToken token)
    {
        Plain(file);
        await using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await stream.WriteAsync(bytes, token); stream.Flush(flushToDisk: true);
    }
    private static PluginImportSnapshotReceipt Receipt(string directory, Header header) => new(header.OperationId,
        Path.Combine(directory, "receipt.json"), new(header.ImportId, header.SourceId, header.Sha256, header.Bytes));
    private sealed record Header([property: JsonRequired] int Version, [property: JsonRequired] Guid OperationId,
        [property: JsonRequired] string RecipientId, [property: JsonRequired] Guid? OwnerProjectId,
        [property: JsonRequired] string ImportId, [property: JsonRequired] string SourceId,
        [property: JsonRequired] string Sha256, [property: JsonRequired] long Bytes);
}

internal sealed record PluginImportSnapshotReceipt(Guid OperationId, string ReceiptPath, PluginImportSnapshotInfo Info);

internal sealed class IsolatedPluginImportSnapshots(IsolatedHostScope scope, string recipient, string directory, Guid? owner) : IPluginImportSnapshots
{
    private PluginImportSnapshotStore Store
    {
        get { PluginImportSnapshotStore.Installation(directory, recipient, owner); return scope.Resolve<PluginImportSnapshotStore>(); }
    }
    public Task<PluginImportSnapshotInfo?> DescribeAsync(string importId, CancellationToken token) => Store.DescribeAsync(recipient, owner, importId, token);
    public Task<PluginImportSnapshot> ReadAsync(string importId, CancellationToken token) => Store.ReadAsync(recipient, owner, importId, token);
}
