using System.Text.Json;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

internal static class DiffVersionChecks
{
    public static async Task RunAsync(Func<Task<GitDiffSnapshot>> read, GitDiffSnapshot original, string repository,
        string worktree, string output, Func<string, string[], Task<string>> git, CancellationToken token)
    {
        var originalVersion = original.Version ?? throw new Exception("Missing snapshot version.");
        Check(originalVersion.Kind == "MetadataOnly", "Large fixture file makes the aggregate observation metadata-only");
        Check(original.Files.All(file => file.Version is not null && IsDigest(file.Version.Id)), "Every listed file has version evidence");
        Check(IsDigest(originalVersion.Id), "Snapshot has a versioned opaque SHA256 digest");
        var repeated = await read();
        Check(repeated.Version == original.Version, "CapturedAt does not invalidate unchanged content");
        Check(repeated.Files.Select(file => file.Version).SequenceEqual(original.Files.Select(file => file.Version)), "Unchanged file evidence is stable");
        var evidence = new List<object>();
        foreach (var path in new[] { "task.txt", "новый & файл.txt", "binary.bin" })
        {
            var fullPath = Path.Combine(worktree, path);
            var bytes = await File.ReadAllBytesAsync(fullPath, token);
            var mtime = File.GetLastWriteTimeUtc(fullPath);
            GitDiffSnapshot changed;
            try
            {
                var modified = bytes.ToArray(); modified[0] ^= 1;
                await File.WriteAllBytesAsync(fullPath, modified, token); File.SetLastWriteTimeUtc(fullPath, mtime);
                changed = await read();
                var oldFile = original.Files.Single(file => file.Path == path);
                var newFile = changed.Files.Single(file => file.Path == path);
                var oldVersion = oldFile.Version ?? throw new Exception("Missing original file version.");
                var newVersion = newFile.Version ?? throw new Exception("Missing modified file version.");
                Check(oldVersion.Kind == "ContentFingerprint" && newVersion.Kind == "ContentFingerprint", "Exact byte fingerprints for " + path);
                Check(changed.Version!.Id != originalVersion.Id && newVersion.Id != oldVersion.Id, "Same-length/same-mtime edit changes evidence: " + path);
                Check(changed.Files.Single(file => file.Path == "shared.txt").Version == original.Files.Single(file => file.Path == "shared.txt").Version,
                    "An unrelated file version remains stable");
                evidence.Add(new { path, before = oldFile.Version, after = newFile.Version });
            }
            finally { await File.WriteAllBytesAsync(fullPath, bytes, token); File.SetLastWriteTimeUtc(fullPath, mtime); }
            Check((await read()).Version == original.Version, "Restoring exact content restores version without relying on mtime");
        }
        var large = Path.Combine(worktree, "большой.txt");
        var largeMtime = File.GetLastWriteTimeUtc(large);
        try
        {
            await using (var file = new FileStream(large, FileMode.Open, FileAccess.Write, FileShare.Read))
                await file.WriteAsync(new byte[] { (byte)'b' }, token);
            File.SetLastWriteTimeUtc(large, largeMtime);
            var observed = (await read()).Files.Single(file => file.Path == "большой.txt");
            Check(observed.Version is { Kind: "MetadataOnly" } && observed.Kind == "Unavailable" && observed.Patch is null,
                "Large unread bytes never receive a content identity claim");
            Check(observed.Version == original.Files.Single(file => file.Path == "большой.txt").Version,
                "Metadata-only evidence may match different bytes; it cannot authorize acceptance as content proof");
            evidence.Add(new { path = "большой.txt", observation = observed.Version, sameMetadataDifferentBytes = true });
        }
        finally
        {
            await using (var file = new FileStream(large, FileMode.Open, FileAccess.Write, FileShare.Read))
                await file.WriteAsync(new byte[] { (byte)'a' }, token);
            File.SetLastWriteTimeUtc(large, largeMtime);
        }
        var ignored = Path.Combine(worktree, "ignored-secret.txt");
        var ignoredBytes = await File.ReadAllBytesAsync(ignored, token);
        try
        {
            await File.WriteAllTextAsync(ignored, "ignored edit", token);
            Check((await read()).Version == original.Version, "Ignored files are outside the observed Diff");
        }
        finally { await File.WriteAllBytesAsync(ignored, ignoredBytes, token); }
        Check(original.Files.Single(file => file.Path == "deleted.txt").Version is { Kind: "ContentFingerprint" } &&
            original.Files.Single(file => file.Path == "переименованный & файл.txt").Version is { Kind: "ContentFingerprint" } &&
            original.Files.Single(file => file.Path == "пустой.txt").Version is { Kind: "ContentFingerprint" } &&
            original.Files.Single(file => file.Path == "legacy.txt").Version is { Kind: "ContentFingerprint" },
            "Absence/rename/empty/non-UTF8 content evidence is independent from text rendering");
        var revived = Path.Combine(worktree, "deleted.txt");
        try
        {
            await File.WriteAllTextAsync(revived, "revived with different content\n", token);
            var snapshot = await read();
            var file = snapshot.Files.Single(file => file.Path == "deleted.txt");
            Check(file.Status != "Deleted" && file.Version != original.Files.Single(item => item.Path == "deleted.txt").Version &&
                snapshot.Version != original.Version, "A deleted file cannot keep its version when its path is recreated");
        }
        finally { File.Delete(revived); }
        var renamed = Path.Combine(worktree, "переименованный & файл.txt");
        var moved = Path.Combine(worktree, "ещё одна редакция имени.txt");
        try
        {
            File.Move(renamed, moved);
            var snapshot = await read();
            Check(snapshot.Version != original.Version && snapshot.Files.Single(file => file.Path == "ещё одна редакция имени.txt").Version !=
                original.Files.Single(file => file.Path == "переименованный & файл.txt").Version, "Renaming identical bytes changes path-bound evidence");
        }
        finally { if (File.Exists(moved)) File.Move(moved, renamed); }
        await using var restarted = new ServiceCollection().AddLogging().AddGitWorkspaces().BuildServiceProvider();
        var reader = restarted.GetRequiredService<IGitDiffReader>();
        Check((await reader.ReadAsync(repository, worktree, "feature/base", false, token)).Version == original.Version,
            "Version survives reader restart and loss of fetch freshness");
        Check((await reader.ReadAsync(repository, worktree, null, false, token)) is { Version: null, Files.Count: 0 }, "Unavailable Diff has no comparable version");
        var scopeA = Path.Combine(output, "version-scope-a"); var scopeB = Path.Combine(output, "version-scope-b");
        var created = new List<string>();
        try
        {
            foreach (var scope in new[] { scopeA, scopeB })
            {
                await git(repository, ["-c", "core.hooksPath=/dev/null", "worktree", "add", "--detach", "--", scope, original.BaseCommit!]);
                created.Add(scope);
            }
            var a = await reader.ReadAsync(repository, scopeA, "feature/base", false, token);
            var b = await reader.ReadAsync(repository, scopeB, "feature/base", false, token);
            Check(a is { State: "Ready", Files.Count: 0, Version.Kind: "ContentFingerprint" } &&
                b is { State: "Ready", Files.Count: 0, Version.Kind: "ContentFingerprint" } && a.Version != b.Version,
                "Equal empty Diffs in different worktrees cannot share scope evidence");
            evidence.Add(new { scopeA = a.Version, scopeB = b.Version });
        }
        finally { foreach (var scope in created) await git(repository, ["worktree", "remove", "--", scope]); }
        Check((await read()).Version == original.Version, "Temporary scope fixtures and reads do not change original evidence");
        await File.WriteAllTextAsync(Path.Combine(output, "diff-version-result.json"),
            JsonSerializer.Serialize(new { original.Version, evidence }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS Diff version evidence: stable across reads/restart; scope/base/content bound; same-mtime text/untracked/binary edits detected; large metadata is explicitly not content proof.");
    }

    private static bool IsDigest(string value) => value.Length == 67 && value.StartsWith("v1:", StringComparison.Ordinal) && value[3..].All(Uri.IsHexDigit);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
