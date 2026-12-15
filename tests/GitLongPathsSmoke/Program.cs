using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "git-long-paths", Guid.NewGuid().ToString("N")));
var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root);
var folder = string.Join('/', "long", new string('a', 65), new string('b', 65), new string('c', 65));
string PathFor(string name) => folder + "/" + name;
var unchanged = PathFor("unchanged.txt"); var modified = PathFor("modified.txt"); var deleted = PathFor("deleted.txt");
var staged = PathFor("staged.txt"); var renamedFrom = PathFor("rename-from.txt"); var renamedTo = PathFor("rename-to.txt"); var added = PathFor("added.txt");
Directory.CreateDirectory(Path.Combine(root, folder));
var baseline = string.Join('\n', Enumerable.Range(1, 30).Select(i => "baseline line " + i)) + "\n";
await Git(true, "init", "--initial-branch=main"); await Git(true, "config", "user.name", "Long path fixture");
await Git(true, "config", "user.email", "fixture@example.invalid"); await Git(true, "config", "core.longpaths", "false");
await File.WriteAllTextAsync(Path.Combine(root, ".gitattributes"), "* -text\n", token);
foreach (var file in new[] { unchanged, modified, deleted, staged, renamedFrom, "short-deleted.txt" })
    await File.WriteAllTextAsync(Path.Combine(root, file), "file: " + file + "\n" + baseline, token);
await Git(true, "add", "."); await Git(true, "commit", "-m", "baseline");
var baseHead = (await Git(true, "rev-parse", "HEAD")).Output.Trim();
await Git(true, "update-ref", "refs/remotes/origin/main", baseHead);
await Git(true, "checkout", "--no-track", "-b", "feature/long-paths", "main");
await File.WriteAllTextAsync(Path.Combine(root, "committed.txt"), "child commit\n", token);
await Git(true, "add", "--", "committed.txt"); await Git(true, "commit", "-m", "child");
await File.WriteAllTextAsync(Path.Combine(root, modified), "file: " + modified + "\n" + baseline.Replace("baseline line 15\n", "changed line 15\n"), token);
await File.WriteAllTextAsync(Path.Combine(root, staged), "staged change\n", token); await Git(true, "add", "--", staged);
File.Move(Path.Combine(root, renamedFrom), Path.Combine(root, renamedTo)); await Git(true, "add", "--", renamedFrom, renamedTo);
File.Delete(Path.Combine(root, deleted)); File.Delete(Path.Combine(root, "short-deleted.txt"));
await File.WriteAllTextAsync(Path.Combine(root, added), "new long path file\n", token);
var fullLength = Path.Combine(root, unchanged).Length;
Check(!OperatingSystem.IsWindows() || fullLength > 260, "Fixture must exceed MAX_PATH.");
var protectedFiles = new[] { ".git/config", ".git/index", ".git/HEAD", unchanged, modified, staged, renamedTo, added, "committed.txt" };
async Task<string[]> Fingerprints() => await Task.WhenAll(protectedFiles.Select(async path => Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root, path), token)))));
var before = await Fingerprints(); var head = (await Git(true, "rev-parse", "HEAD")).Output;
var nativeDefault = await Git(false, "diff", "--name-only", "--diff-filter=D", "-z", baseHead, "--");
var nativeLong = await Git(true, "diff", "--name-only", "--diff-filter=D", "-z", baseHead, "--");
var nativeEvidence = new { defaultOptions = new { nativeDefault.ExitCode, nativeDefault.Output, nativeDefault.Error },
    longPaths = new { nativeLong.ExitCode, nativeLong.Output, nativeLong.Error } };
await using var services = new ServiceCollection().AddLogging().AddGitWorkspaces().BuildServiceProvider();
var reader = services.GetRequiredService<IGitWorktreeReader>();
var unstaged = await reader.ReadChangesAsync(root, root, "Unstaged", token);
var parent = await services.GetRequiredService<IGitParentDiffReader>().ReadParentChangesAsync(root, root, token);
if (args.Contains("--expect-regression"))
{
    Check(OperatingSystem.IsWindows(), "The false-deletion reproduction is Windows-only.");
    Check(File.Exists(Path.Combine(root, unchanged)) && nativeDefault.Output.Split('\0').Contains(unchanged) && !nativeLong.Output.Split('\0').Contains(unchanged), "Native false deletion must disappear with invocation-local longpaths.");
    Check(parent.State == "Ready" && parent.Files.Any(file => file.Path == unchanged && file.Status == "Deleted"), "The unpatched production parent reader must reproduce the false deletion.");
    await Save(new { reproduced = true, fullLength, unchanged, unstaged, parent, nativeEvidence });
    Console.WriteLine("REPRODUCED existing long file falsely Deleted by production reader: " + output); return;
}
Check(unstaged.State == "Ready", "Unstaged unavailable: " + unstaged.Message);
Check(!unstaged.Files.Any(file => file.Path == unchanged || file.Path == staged || file.Path == renamedTo), "Unchanged/staged files must not become phantom unstaged deletions.");
Demand(unstaged, modified, "Modified"); Demand(unstaged, deleted, "Deleted"); Demand(unstaged, "short-deleted.txt", "Deleted"); Demand(unstaged, added, "Added");
Check(unstaged.Files.Single(file => file.Path == modified).Patch!.Contains("+changed line 15"), "The actual changed text must be readable at the long path.");
var stagedSnapshot = await reader.ReadChangesAsync(root, root, "Staged", token);
Check(stagedSnapshot.State == "Ready", "Staged unavailable: " + stagedSnapshot.Message);
Demand(stagedSnapshot, staged, "Modified"); Demand(stagedSnapshot, renamedTo, "Renamed");
Check(stagedSnapshot.Files.Single(file => file.Path == renamedTo).OldPath == renamedFrom, "Long path rename lost its original address.");
Check(parent.State == "Ready", "Parent unavailable: " + parent.Message);
Check(!parent.Files.Any(file => file.Path == unchanged), "Parent must not show unchanged existing long files as deleted.");
Demand(parent, modified, "Modified"); Demand(parent, deleted, "Deleted"); Demand(parent, "committed.txt", "Added");
var remote = await reader.ReadDiffAsync(root, root, "main", false, token);
Check(remote.State == "Ready" && !remote.Files.Any(file => file.Path == unchanged), "Origin/base read contains a false deletion or is unavailable.");
var selected = unstaged.Files.Single(file => file.Path == modified);
var context = await services.GetRequiredService<IGitFileContextReader>().ReadAsync(root, root, "Unstaged", selected.Id, selected.Version!, 25, token);
Check(context.Patch.Contains("+changed line 15") && context.Patch.Contains("baseline line 1"), "Expanded context must read the actual long path.");
var after = await Fingerprints(); var afterHead = (await Git(true, "rev-parse", "HEAD")).Output;
Check(before.SequenceEqual(after) && head == afterHead, "Reads changed config/index/HEAD/user bytes.");
Check((await Git(true, "config", "--local", "--get", "core.longpaths")).Output.Trim() == "false", "Reader must not write repository config.");
await Save(new { passed = true, fullLength, invocationLocal = true, configuredLongPaths = false, unchangedBytes = true,
    comparisons = new[] { "Unstaged", "Staged", "Parent", "Base", "Context" }, unstaged, staged = stagedSnapshot, parent, nativeEvidence });
Console.WriteLine("PASS long-path real Git/native status/diff/rename/deletion/context and immutable config/index/HEAD: " + output);

Task Save(object result) => File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }), token);
static void Demand(GitDiffSnapshot snapshot, string path, string status) => Check(snapshot.Files.Any(file => file.Path == path && file.Status == status), "Expected " + status + " for " + path);
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
async Task<(int ExitCode, string Output, string Error)> Git(bool longPaths, params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in new[] { "--no-optional-locks", "--literal-pathspecs", "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgsign=false" }.Concat(longPaths ? ["-c", "core.longpaths=true"] : Array.Empty<string>()).Concat(arguments)) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
    await process.WaitForExitAsync(token); var result = (process.ExitCode, await stdout, await stderr);
    if (result.ExitCode != 0) throw new Exception("Owned fixture git failed: " + string.Join(' ', arguments) + " " + result.Item3);
    return result;
}
