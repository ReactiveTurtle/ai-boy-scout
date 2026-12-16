using System.Diagnostics;
using System.Text.Json;
using TodoGraph.Plugins.Host;
using static TodoGraph.Plugins.Host.PluginRetirementEvidence;

internal static class RetirementEvidenceScenario
{
    private const string Retired = "retired-proof", Replacement = "replacement-proof", Unrelated = "unrelated-proof";
    private static readonly Guid Operation = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly Guid OtherOperation = Guid.Parse("11111111-2222-3333-4444-555555555555");

    internal static void VerifyUpdaterArtifacts(string directory)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Updater artifact proof requires Windows.");
        var root = Path.GetFullPath(directory);
        foreach (var name in new[] { "success", "execution-possible", "move-failure-1", "move-failure-2", "move-failure-3" })
        {
            var catalog = Path.Combine(root, name, "installed");
            Require(Directory.Exists(catalog), "Expected an existing owned filesystem fixture, not a new/production path.");
            var evidence = PluginRetirementEvidence.Read(catalog);
            Require(evidence.Observations.Count == 0 && evidence.Diagnostics.Count == 0,
                name + ": restored/committed publication left a pending startup fence");
        }
        var pendingCatalog = Path.Combine(root, "pending-startup-evidence", "installed");
        using var proof = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "pending-startup-evidence", "pending-proof.json")));
        var pending = PluginRetirementEvidence.Read(pendingCatalog); var operation = proof.RootElement.GetProperty("OperationId").GetString();
        Require(pending.Diagnostics.Count == 0 && pending.Observations.Count == 1, "Actual updater namespace was not exactly discovered by the host.");
        var observation = pending.Observations.Single();
        Require(observation.OperationId.ToString("N") == operation && observation.RetiredId == Retired && observation.ReplacementId == Replacement &&
            Path.GetFullPath(observation.Path) == Path.GetFullPath(proof.RootElement.GetProperty("FencePath").GetString()!),
            "Updater pending evidence resolved a different operation/pair/path");
        var blocked = PluginRetirementStartupFence.Read(pendingCatalog);
        Require(blocked.SetEquals(new[] { Retired, Replacement }), "Actual updater evidence did not fence exactly both participants.");
        File.WriteAllText(Path.Combine(root, "host-evidence-result.json"), JsonSerializer.Serialize(new
        { passed = true, actualUpdaterArtifacts = true, exactPendingPairRefused = true, restoredAndCommittedUnfenced = true, productionTouched = false }));
        Console.WriteLine("PASS host reads actual updater pending/archived evidence, both exact IDs fenced, terminal cases clear: " + root);
    }

    internal static void Run()
    {
        var root = Path.GetFullPath(Path.Combine("artifacts", "retirement-fixture-" + Guid.NewGuid().ToString("N")));
        var caseNumber = 0;
        Require(!Path.Exists(root), "Fixture root must be new.");
        Directory.CreateDirectory(root);
        try
        {
            Case("absent-root", f =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f.Root)!);
                Expect(f.Read());
                Require(!Path.Exists(f.Root), "Reading created a retirement root.");
            });
            if (OperatingSystem.IsWindows()) RunWindows();
            else RunPathOnly();
        }
        finally { Directory.Delete(root, recursive: true); }

        Console.WriteLine("PASS retirement evidence identity discovery only");

        void RunPathOnly()
        {
            Case("non-windows-pair-and-owner-only", f =>
            {
                var pair = f.Pair();
                // This payload would add a peer that is not present in the claim path on Windows.
                var claim = f.WriteClaim(Replacement, Operation, f.Payload(Operation, Unrelated, Replacement));
                var result = f.Read();
                ExpectObservations(result, pair);
                Require(result.Diagnostics.Count == 2, "Expected one path-only diagnostic and one claim-owner clue.");
                DiagnosticAt(result, f.Root, "discovery is path-only");
                DiagnosticAt(result, claim, "claim contents were not read", Replacement);
            });
            if (!OperatingSystem.IsLinux()) return;

            Case("linux-fifo-claim-is-not-opened", f =>
            {
                var pair = f.Pair();
                var owner = Directory.CreateDirectory(Path.Combine(f.Root, "claims", Unrelated)).FullName;
                var fifo = Path.Combine(owner, OtherOperation.ToString("N") + ".json");
                var start = new ProcessStartInfo("mkfifo") { UseShellExecute = false, ArgumentList = { fifo } };
                using var command = Process.Start(start)!;
                if (!command.WaitForExit(5000))
                {
                    command.Kill();
                    throw new InvalidOperationException("Timed out creating the fixture FIFO.");
                }
                Require(command.ExitCode == 0, "Could not create the fixture FIFO.");

                // No writer is attached: a blocking open must fail the test, not hang the scenario.
                var result = Task.Run(f.Read).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                ExpectObservations(result, pair);
                Require(result.Diagnostics.Count == 2, "Expected Linux path-only and FIFO-owner diagnostics.");
                DiagnosticAt(result, f.Root, "discovery is path-only");
                DiagnosticAt(result, fifo, "claim contents were not read", Unrelated);
            });
        }

        void RunWindows()
        {
            Case("plain-pair-with-reciprocal-claims", f =>
            {
                var pair = f.Pair();
                // Discovery must not read or interpret journal content.
                File.WriteAllText(Path.Combine(pair.Path, "journal.json"), "not JSON");
                var retiredClaim = f.Claim(Retired);
                var replacementClaim = f.Claim(Replacement);
                Expect(f.Read(), pair, retiredClaim, replacementClaim);
            });
            Case("pair-path-only", f =>
            {
                var pair = f.Pair();
                Expect(f.Read(), pair);
            });
            Case("claims-only", f =>
            {
                var retiredClaim = f.Claim(Retired);
                var replacementClaim = f.Claim(Replacement);
                Expect(f.Read(), retiredClaim, replacementClaim);
            });
            Case("empty-known-directories-retain-only-path-identities", f =>
            {
                var retired = Directory.CreateDirectory(Path.Combine(f.Root, "pairs", Retired)).FullName;
                var owner = Directory.CreateDirectory(Path.Combine(f.Root, "claims", Replacement)).FullName;
                var result = f.Read();
                ExpectObservations(result);
                Require(result.Diagnostics.Count == 2, "Expected one empty diagnostic per known directory.");
                const string empty = "Empty retirement evidence directory";
                DiagnosticAt(result, retired, empty, Retired);
                DiagnosticAt(result, owner, empty, Replacement);

                var replacement = Directory.CreateDirectory(Path.Combine(retired, Replacement)).FullName;
                result = f.Read();
                ExpectObservations(result);
                Require(result.Diagnostics.Count == 2, "The now nonempty retired directory must not be reported as empty.");
                DiagnosticAt(result, replacement, empty, Retired, Replacement);
                DiagnosticAt(result, owner, empty, Replacement);
            });
            Case("malformed-oversize-and-duplicate-key-claims", f =>
            {
                var malformed = f.WriteClaim(Retired, Operation, "{");
                var valid = f.Payload(Operation, Retired, Replacement);
                var oversized = f.WriteClaim(Replacement, Operation, valid.PadRight(4097));
                var duplicate = f.WriteClaim(Retired, OtherOperation,
                    f.Payload(OtherOperation, Retired, Replacement).Insert(1, "\"RetiredId\":\"unrelated-proof\","));
                var atLimit = f.WriteClaim(Replacement, OtherOperation,
                    f.Payload(OtherOperation, Retired, Replacement).PadRight(4096));
                var result = f.Read();
                ExpectObservations(result, new Observation(OtherOperation, Retired, Replacement, atLimit, Replacement));
                Require(result.Diagnostics.Count == 3, "Expected three rejected claims.");
                DiagnosticAt(result, malformed, "Cannot read retirement claim", Retired);
                DiagnosticAt(result, oversized, "exceeds the byte limit", Replacement);
                DiagnosticAt(result, duplicate, "Cannot read retirement claim", Retired);
            });
            Case("catalog-operation-owner-mismatches", f =>
            {
                var foreign = new Fixture(root, "foreign-catalog");
                var wrongCatalog = f.WriteClaim(Retired, Operation, foreign.Payload(Operation, Retired, Unrelated));
                var wrongOperation = f.WriteClaim(Replacement, Operation, f.Payload(OtherOperation, Unrelated, Replacement));
                var wrongOwner = f.WriteClaim(Retired, OtherOperation, f.Payload(OtherOperation, Unrelated, Replacement));
                var result = f.Read();
                ExpectObservations(result);
                Require(result.Diagnostics.Count == 3, "Expected three mismatches.");
                const string mismatch = "does not match the canonical catalog, operation and owner";
                DiagnosticAt(result, wrongCatalog, mismatch, Retired);
                DiagnosticAt(result, wrongOperation, mismatch, Replacement);
                DiagnosticAt(result, wrongOwner, mismatch, Retired);
            });
            Case("duplicate-and-overlapping-observations-are-not-merged", f =>
            {
                const string overlap = "overlap-proof";
                Observation[] observations = [f.Pair(), f.Claim(Retired), f.Claim(Replacement),
                    f.Pair(replacement: overlap), f.Claim(overlap, replacement: overlap), f.Pair(OtherOperation)];
                Expect(f.Read(), observations);
            });
            Case("malformed-hierarchy-with-reciprocal-evidence", f =>
            {
                var malformedReplacement = Directory.CreateDirectory(Path.Combine(f.Root, "pairs", Retired, "INVALID")).FullName;
                var malformedOperation = Directory.CreateDirectory(Path.Combine(f.Root, "pairs", Retired, Replacement,
                    Operation.ToString("N").ToUpperInvariant())).FullName;
                var malformedOwner = Directory.CreateDirectory(Path.Combine(f.Root, "claims", "INVALID")).FullName;
                var malformedClaim = Path.Combine(f.Root, "claims", Retired, "bad-operation.json");
                var unknown = Directory.CreateDirectory(Path.Combine(f.Root, Unrelated)).FullName;
                var retiredClaim = f.Claim(Retired);
                var replacementClaim = f.Claim(Replacement);
                File.WriteAllText(malformedClaim, f.Payload(Operation, Retired, Unrelated));
                var result = f.Read();
                ExpectObservations(result, retiredClaim, replacementClaim);
                Require(result.Diagnostics.Count == 5, "Expected five hierarchy diagnostics.");
                DiagnosticAt(result, malformedReplacement, "Invalid replacement ID", Retired);
                DiagnosticAt(result, malformedOperation, "Noncanonical retirement operation name", Retired, Replacement);
                DiagnosticAt(result, malformedOwner, "Noncanonical retirement claim owner ID");
                DiagnosticAt(result, malformedClaim, "Noncanonical retirement claim filename", Retired);
                DiagnosticAt(result, unknown, "Unexpected retirement namespace name");
            });
            Case("root-enumeration-boundary", f =>
            {
                for (var i = 0; i < 64; i++) Directory.CreateDirectory(Path.Combine(f.Root, $"unknown-{i}"));
                var exact = f.Read();
                ExpectObservations(exact);
                Require(exact.Diagnostics.Count == 64 && exact.Diagnostics.All(d =>
                    d.KnownIds.Count == 0 && d.Message.Contains("Unexpected retirement namespace name", StringComparison.Ordinal)),
                    "All 64 root entries must be visited without attributing IDs.");
                Directory.CreateDirectory(Path.Combine(f.Root, "overflow"));
                var overflow = f.Read();
                ExpectObservations(overflow);
                Require(overflow.Diagnostics.Count == 65, "Expected 64 visited root entries and one overflow diagnostic.");
                DiagnosticAt(overflow, f.Root, "entry limit reached");
            });
            Case("root-overflow-still-inspects-both-canonical-namespace-paths", f =>
            {
                for (var i = 0; i < 64; i++) Directory.CreateDirectory(Path.Combine(f.Root, $"000-{i:D2}"));
                var pair = f.Pair();
                var claim = f.Claim(Replacement);
                Require(Directory.EnumerateFileSystemEntries(f.Root, "*",
                        new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).Take(64)
                    .All(path => Path.GetFileName(path).StartsWith("000-", StringComparison.Ordinal)),
                    "Fixture requires both namespaces to be beyond the root enumeration limit.");

                var result = f.Read();
                ExpectObservations(result);
                Require(result.Diagnostics.Count == 69 && result.Diagnostics.Count(d => d.KnownIds.Count != 0) == 2,
                    "Expected 64 unattributed noise entries, overflow, two namespace diagnostics, and two identity clues.");
                DiagnosticAt(result, f.Root, "entry limit reached");
                foreach (var name in new[] { "pairs", "claims" })
                    DiagnosticAt(result, Path.Combine(f.Root, name), "Exact retirement namespace name was not verified");
                DiagnosticAt(result, pair.Path, "Retirement identity clue", Retired, Replacement);
                DiagnosticAt(result, claim.Path, "Retirement identity clue", Retired, Replacement);
            });
            Case("wrong-case-namespace-paths-yield-diagnostic-clues-not-observations", f =>
            {
                var pair = f.Pair();
                var claim = f.Claim(Retired);
                foreach (var name in new[] { "pairs", "claims" })
                {
                    var path = Path.Combine(f.Root, name);
                    var staging = path + "-staging";
                    Directory.Move(path, staging);
                    Directory.Move(staging, Path.Combine(f.Root, name.ToUpperInvariant()));
                }

                var result = f.Read();
                ExpectObservations(result);
                Require(result.Diagnostics.Count == 6, "Expected name and casing diagnostics plus an identity clue for each namespace.");
                foreach (var name in new[] { "pairs", "claims" })
                {
                    DiagnosticAt(result, Path.Combine(f.Root, name.ToUpperInvariant()), "Unexpected retirement namespace name");
                    DiagnosticAt(result, Path.Combine(f.Root, name), "Exact retirement namespace name was not verified");
                }
                DiagnosticAt(result, pair.Path, "namespace without verified exact casing", Retired, Replacement);
                DiagnosticAt(result, claim.Path, "namespace without verified exact casing", Retired, Replacement);
            });
            Case("wrong-case-namespace-junction-is-not-followed", f =>
            {
                var claim = f.Claim(Replacement);
                var target = Path.Combine(f.Root, "link-target");
                Directory.CreateDirectory(Path.Combine(target, Unrelated, Replacement, Operation.ToString("N")));
                var alias = Path.Combine(f.Root, "PAIRS");
                try
                {
                    // Fixed relative names, both inside this new fixture. No privilege elevation or external target.
                    using var command = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                        "/d /c mklink /J PAIRS link-target") { WorkingDirectory = f.Root, UseShellExecute = false })!;
                    if (!command.WaitForExit(5000))
                    {
                        command.Kill();
                        command.WaitForExit();
                        throw new InvalidOperationException("Timed out creating the fixture junction.");
                    }
                    Require(command.ExitCode == 0, "Could not create the fixture junction.");
                    Require((File.GetAttributes(alias) & FileAttributes.ReparsePoint) != 0 &&
                        string.Equals(Directory.ResolveLinkTarget(alias, returnFinalTarget: true)?.FullName,
                            target, StringComparison.OrdinalIgnoreCase),
                        "Junction must resolve only to its owned fixture target.");

                    var result = f.Read();
                    ExpectObservations(result, claim);
                    Require(result.Diagnostics.Count == 3, "Expected only namespace/root diagnostics, with no identities from the junction target.");
                    DiagnosticAt(result, alias, "Unexpected retirement namespace name");
                    DiagnosticAt(result, target, "Unexpected retirement namespace name");
                    DiagnosticAt(result, Path.Combine(f.Root, "pairs"), "Cannot inspect retirement namespace");
                }
                finally { if (Directory.Exists(alias)) Directory.Delete(alias); }
            });
            Case("namespace-budget-includes-descendants-and-does-not-consume-pairs-budget", f =>
            {
                var pair = f.Pair();
                var owner = Directory.CreateDirectory(Path.Combine(f.Root, "claims", Retired)).FullName;
                for (var i = 0; i < 4095; i++) File.WriteAllText(Path.Combine(owner, $"bad-{i}"), "");
                var exact = f.Read();
                ExpectObservations(exact, pair);
                Require(exact.Diagnostics.Count == 4095 && exact.Diagnostics.All(d => d.KnownIds.SequenceEqual([Retired]) &&
                    d.Message.Contains("Noncanonical retirement claim filename", StringComparison.Ordinal)),
                    "At 4096 entries (including owner), all claim files must be visited without a limit diagnostic.");
                File.WriteAllText(Path.Combine(owner, "overflow"), "");
                var overflow = f.Read();
                ExpectObservations(overflow, pair);
                Require(overflow.Diagnostics.Count == 4096, "Expected 4095 visited files and one overflow diagnostic.");
                DiagnosticAt(overflow, owner, "entry limit reached", Retired);
            });
            Case("unreadable-claim-preserves-owner-and-reciprocal-evidence", f =>
            {
                var locked = f.Claim(Retired);
                var reciprocal = f.Claim(Replacement);
                using var exclusive = File.Open(locked.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var result = f.Read();
                ExpectObservations(result, reciprocal);
                Require(result.Diagnostics.Count == 1, "Expected one unreadable claim diagnostic.");
                DiagnosticAt(result, locked.Path, "Cannot read retirement claim", Retired);
            });
        }
        void Case(string name, Action<Fixture> check)
        {
            try { check(new(root, $"case-{++caseNumber}")); }
            catch (Exception error) { throw new InvalidOperationException($"Retirement evidence case '{name}' failed.", error); }
            Console.WriteLine("PASS " + name);
        }
    }

    private static void Expect(Result result, params Observation[] expected)
    {
        ExpectObservations(result, expected);
        Require(result.Diagnostics.Count == 0, "Unexpected diagnostics: " + JsonSerializer.Serialize(result.Diagnostics));
    }

    private static void ExpectObservations(Result result, params Observation[] expected) =>
        Require(result.Observations.OrderBy(o => o.Path, StringComparer.Ordinal)
            .SequenceEqual(expected.OrderBy(o => o.Path, StringComparer.Ordinal)),
            $"Expected observations {JsonSerializer.Serialize(expected)}; got {JsonSerializer.Serialize(result.Observations)}.");

    private static void DiagnosticAt(Result result, string path, string reason, params string[] knownIds)
    {
        var diagnostic = result.Diagnostics.Single(d => d.Path == path);
        Require(diagnostic.Message.Contains(reason, StringComparison.Ordinal) &&
            diagnostic.KnownIds.Order(StringComparer.Ordinal).SequenceEqual(knownIds.Order(StringComparer.Ordinal)),
            $"Expected diagnostic '{reason}' for [{string.Join(", ", knownIds)}] at {path}; got {JsonSerializer.Serialize(diagnostic)}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Fixture(string root, string name)
    {
        private readonly string catalog = Directory.CreateDirectory(Path.Combine(root, name, "app", "plugins")).FullName;
        public string Root => PluginUpdateStartupFence.StoreFor(catalog) + ".retirements";

        public Result Read() => PluginRetirementEvidence.Read(catalog);

        public Observation Pair(Guid? operation = null, string replacement = Replacement)
        {
            var id = operation ?? Operation;
            var path = Directory.CreateDirectory(Path.Combine(Root, "pairs", Retired, replacement, id.ToString("N"))).FullName;
            return new(id, Retired, replacement, path, ClaimOwnerId: null);
        }

        public Observation Claim(string owner, string replacement = Replacement) =>
            new(Operation, Retired, replacement, WriteClaim(owner, Operation, Payload(Operation, Retired, replacement)), owner);

        public string Payload(Guid operation, string retired, string replacement) => JsonSerializer.Serialize(new
        {
            Kind = "TodoGraphRetirementClaimV1", CatalogHash = Path.GetFileName(PluginUpdateStartupFence.StoreFor(catalog)),
            OperationId = operation.ToString("N"), RetiredId = retired, ReplacementId = replacement
        });

        public string WriteClaim(string owner, Guid operation, string content)
        {
            var directory = Directory.CreateDirectory(Path.Combine(Root, "claims", owner)).FullName;
            var path = Path.Combine(directory, operation.ToString("N") + ".json");
            File.WriteAllText(path, content);
            return path;
        }
    }
}
