using System.Text.Json;
using System.Text.RegularExpressions;

namespace TodoGraph.Plugins.Host;

// Discovery only. Neither an observation nor the absence of one authorizes execution.
internal static class PluginRetirementEvidence
{
    private const int RootEntryLimit = 64;
    private const int NamespaceEntryLimit = 4096;
    private const int ClaimByteLimit = 4096;

    // A null ClaimOwnerId denotes an exact pair directory, not a claim or a journal check.
    internal sealed record Observation(Guid OperationId, string RetiredId, string ReplacementId,
        string Path, string? ClaimOwnerId);

    internal sealed record Diagnostic(string Path, string Message, IReadOnlyList<string> KnownIds);
    internal sealed record Result(IReadOnlyList<Observation> Observations, IReadOnlyList<Diagnostic> Diagnostics);

    private sealed class Budget(int remaining)
    {
        internal int Remaining = remaining;
    }

    internal static Result Read(string pluginDirectory)
    {
        var store = PluginUpdateStartupFence.StoreFor(pluginDirectory);
        var root = store + ".retirements";
        var catalogHash = Path.GetFileName(store);
        var observations = new List<Observation>();
        var diagnostics = new List<Diagnostic>();
        var windows = OperatingSystem.IsWindows();

        if (RootExists(root))
        {
            if (!windows)
                Report(root, "Retirement publishing is unsupported outside Windows; discovery is path-only and claim contents are not read.");

            var exactPairs = false;
            var exactClaims = false;
            Scan(root, new(RootEntryLimit), [], (path, name) =>
            {
                if (name == "pairs") exactPairs = true;
                else if (name == "claims") exactClaims = true;
                else Report(path, "Unexpected retirement namespace name.");
            });
            ReadNamespace("pairs", exactPairs, ReadPairs);
            ReadNamespace("claims", exactClaims, ReadClaims);
        }

        return new(observations.AsReadOnly(), diagnostics.AsReadOnly());

        void Report(string path, string message, params string[] knownIds) =>
            diagnostics.Add(new(path, message, Array.AsReadOnly(knownIds)));

        bool RootExists(string path)
        {
            // Same plain-path policy as PluginCatalog. Probe ancestors first, without Exists(),
            // which can hide inaccessible entries and some dangling links.
            var ancestors = new Stack<string>();
            for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
                ancestors.Push(current);
            foreach (var ancestor in ancestors)
            {
                try { DemandPlainEntry(ancestor, directory: true); }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                { return false; }
                catch (Exception error) when (IsReadFault(error))
                {
                    Report(path, $"Cannot inspect retirement root via '{ancestor}': {error.Message}");
                    return false;
                }
            }
            return true;
        }

        void ReadNamespace(string name, bool exactNameSeen, Action<string, Budget, bool> read)
        {
            var path = Path.Combine(root, name);
            if (!exactNameSeen)
            {
                // A direct Windows lookup may resolve a case alias. Use it to recover identities
                // even after a truncated root listing, but never treat it as canonical provenance.
                try { DemandPlainEntry(path, directory: true); }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return; }
                catch (Exception error) when (IsReadFault(error))
                { Report(path, "Cannot inspect retirement namespace: " + error.Message); return; }
                Report(path, "Exact retirement namespace name was not verified; coverage is incomplete.");
            }
            read(path, new(NamespaceEntryLimit), exactNameSeen);
        }

        void Record(Observation observation, bool exactNamespace)
        {
            if (exactNamespace) observations.Add(observation);
            else Report(observation.Path, "Retirement identity clue from a namespace without verified exact casing.",
                observation.RetiredId, observation.ReplacementId);
        }

        void Scan(string directory, Budget budget, string[] knownIds, Action<string, string> visit)
        {
            try
            {
                DemandPlainEntry(directory, directory: true);
                var empty = true;
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*",
                    new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    empty = false;
                    if (budget.Remaining == 0)
                    {
                        Report(directory, "Retirement discovery entry limit reached; coverage is incomplete.", knownIds);
                        break;
                    }
                    budget.Remaining--;
                    visit(entry, Path.GetFileName(entry));
                }
                if (empty && knownIds.Length != 0)
                    Report(directory, "Empty retirement evidence directory; coverage is incomplete.", knownIds);
            }
            catch (Exception error) when (IsReadFault(error))
            { Report(directory, "Cannot enumerate retirement evidence: " + error.Message, knownIds); }
        }

        void ReadPairs(string pairs, Budget budget, bool exactNamespace) => Scan(pairs, budget, [], (retiredPath, retiredId) =>
        {
            if (!IsPluginId(retiredId)) { Report(retiredPath, "Noncanonical retired ID."); return; }
            Scan(retiredPath, budget, [retiredId], (replacementPath, replacementId) =>
            {
                if (!IsPluginId(replacementId) || replacementId == retiredId)
                { Report(replacementPath, "Invalid replacement ID.", retiredId); return; }
                Scan(replacementPath, budget, [retiredId, replacementId], (operationPath, name) =>
                {
                    if (!TryOperationId(name, out var operationId))
                    { Report(operationPath, "Noncanonical retirement operation name.", retiredId, replacementId); return; }
                    try
                    {
                        DemandPlainEntry(operationPath, directory: true);
                        Record(new(operationId, retiredId, replacementId, operationPath, ClaimOwnerId: null), exactNamespace);
                    }
                    catch (Exception error) when (IsReadFault(error))
                    { Report(operationPath, "Cannot inspect retirement pair: " + error.Message, retiredId, replacementId); }
                });
            });
        });

        void ReadClaims(string claims, Budget budget, bool exactNamespace) => Scan(claims, budget, [], (ownerPath, ownerId) =>
        {
            if (!IsPluginId(ownerId)) { Report(ownerPath, "Noncanonical retirement claim owner ID."); return; }
            Scan(ownerPath, budget, [ownerId], (claimPath, name) =>
            {
                if (!name.EndsWith(".json", StringComparison.Ordinal) || !TryOperationId(name[..^5], out var operationId))
                { Report(claimPath, "Noncanonical retirement claim filename.", ownerId); return; }
                // Plain-file attributes alone do not rule out FIFOs on Unix. Do not open the path.
                if (!windows)
                {
                    Report(claimPath, "Retirement claim contents were not read outside Windows; only the owner ID is known.", ownerId);
                    return;
                }
                try { Record(ReadClaim(claimPath, catalogHash, ownerId, operationId), exactNamespace); }
                catch (Exception error) when (IsReadFault(error) || error is JsonException or InvalidOperationException)
                { Report(claimPath, "Cannot read retirement claim: " + error.Message, ownerId); }
            });
        });
    }

    private static Observation ReadClaim(string path, string catalogHash, string ownerId, Guid operationId)
    {
        DemandPlainEntry(path, directory: false);
        using var stream = File.OpenRead(path);
        // Bound actual bytes read, not only the file's reported length.
        var bytes = new byte[ClaimByteLimit + 1];
        var length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > ClaimByteLimit) throw new InvalidDataException("Retirement claim exceeds the byte limit.");
        using var document = JsonDocument.Parse(bytes.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 2 });
        var claim = document.RootElement;
        // Five exact keys and no extras (including duplicate keys).
        if (claim.ValueKind != JsonValueKind.Object || claim.EnumerateObject().Count() != 5 ||
            Text("Kind") != "TodoGraphRetirementClaimV1" || Text("CatalogHash") != catalogHash ||
            Text("OperationId") != operationId.ToString("N") ||
            Text("RetiredId") is not { } retiredId || !IsPluginId(retiredId) ||
            Text("ReplacementId") is not { } replacementId || !IsPluginId(replacementId) ||
            retiredId == replacementId || (ownerId != retiredId && ownerId != replacementId))
            throw new InvalidDataException("Retirement claim does not match the canonical catalog, operation and owner.");
        return new(operationId, retiredId, replacementId, path, ownerId);

        string? Text(string name) => claim.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
    }

    private static bool IsPluginId(string id) => Regex.IsMatch(id, @"\A[a-z][a-z0-9-]{1,63}\z");

    private static bool TryOperationId(string name, out Guid id) =>
        Guid.TryParseExact(name, "N", out id) && id != Guid.Empty && name == id.ToString("N");

    private static void DemandPlainEntry(string path, bool directory)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
            ((attributes & FileAttributes.Directory) != 0) != directory)
            throw new IOException(directory ? "Expected a plain directory." : "Expected a plain file.");
    }

    private static bool IsReadFault(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException;
}
