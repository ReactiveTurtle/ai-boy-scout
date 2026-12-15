using System.Text.Json;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "inline-comment-validator", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
// Reuse the owning fixture's production-parser checks without running its Git setup or browser.
InlineValidatorChecks.Run();
File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { status = "PASS", gitCalls = 0, nativeCalls = 0,
    scope = "Production line-validator old/new/context/hunks/limits/fail-closed checks; not HTTP/Git/UI E2E" }));
Console.WriteLine("Evidence: " + root);
