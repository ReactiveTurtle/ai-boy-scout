using System.Diagnostics;
using TodoGraph.Infrastructure.RuleReviews;

if (args.Length != 1) throw new ArgumentException("Supply the approved temporary root.");
var root = Directory.CreateDirectory(Path.Combine(args[0], "rule-review-inputs-" + Guid.NewGuid().ToString("N"))).FullName;
void Git(params string[] args)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in args) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEnd(); var error = process.StandardError.ReadToEnd(); process.WaitForExit();
    if (process.ExitCode != 0) throw new Exception(output + error);
}
Git("init", "-b", "main"); Git("config", "user.name", "Fixture"); Git("config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), "Explicit rule");
await File.WriteAllTextAsync(Path.Combine(root, "code.cs"), "base");
Directory.CreateDirectory(Path.Combine(root, "src", "Artifacts"));
await File.WriteAllTextAsync(Path.Combine(root, "src", "Artifacts", "Model.cs"), "This is real source, not a build output.");
Git("add", "."); Git("commit", "-m", "Fixture base"); Git("switch", "-c", "task");
var sources = await RuleReviewInputs.SourcesAsync(root, ["AGENTS.md"], default);
async Task<string> Capture() => (await RuleReviewInputs.CaptureAsync(root, "main", ["."], sources, [], "fixture/checker", null, default)).Fingerprint;
var baseline = await Capture();
Check((await RuleReviewInputs.CaptureAsync(root, "main", ["."], sources, [], "fixture/checker", null, default)).Files.Any(file => file.Path == "after/src/Artifacts/Model.cs"), "Source was silently excluded by an output-like directory name.");
await File.WriteAllTextAsync(Path.Combine(root, "code.cs"), "changed"); var dirty = await Capture(); Check(dirty != baseline, "Dirty edit missed.");
Git("add", "code.cs"); var staged = await Capture(); Check(staged != dirty, "Staged content identity missed.");
Git("commit", "-m", "Fixture content"); Check(await Capture() == staged, "Pure commit invalidated identical inputs.");
await File.WriteAllTextAsync(Path.Combine(root, "new.cs"), "untracked"); var added = await Capture(); Check(added != staged, "Selected untracked source missed.");
File.Delete(Path.Combine(root, "code.cs")); Check(await Capture() != added, "Deletion missed.");
await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), "Changed rule");
Check(!await RuleReviewInputs.SourcesCurrentAsync(root, sources, default), "Changed source remained current.");
try { await RuleReviewInputs.SourcesAsync(root, ["../outside.md"], default); throw new Exception("Traversal accepted."); } catch (ArgumentException) { }
await File.WriteAllTextAsync(Path.Combine(root, ".env"), "secret fixture");
try { await RuleReviewInputs.CaptureAsync(root, "main", ["."], sources, [], "fixture/checker", null, default); throw new Exception("Secret path imported."); } catch (InvalidOperationException) { }
Console.WriteLine("PASS: own base; dirty/staged/untracked/deleted content; pure commit stability; source changes; traversal; known secret paths. Fixture: " + root);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
