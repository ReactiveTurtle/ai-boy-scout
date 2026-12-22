using System.Reflection;
using System.Text.Json;
using SessionManagement;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is not [var output] || Directory.Exists(output)) throw new Exception("Use a new private fixture output.");
if (Environment.Version.Major != 10) throw new Exception("The actual G1 golden must execute on .NET10.");
Directory.CreateDirectory(output);
var assembly = typeof(SessionManagementModule).Assembly;
var owner = assembly.GetType("SessionManagement.ExternalChatSessions", true)!;
var entity = assembly.GetType("SessionManagement.Persistence.StoredExternalContinuation", true)!;
var fingerprint = owner.GetMethod("Fingerprint", BindingFlags.NonPublic | BindingFlags.Static)!;
var normalize = owner.GetMethod("Normalize", BindingFlags.NonPublic | BindingFlags.Static)!;
var project = Guid.Parse("12345678-9abc-4def-8123-456789abcdef");
var link = Guid.Parse("23456789-abcd-4ef0-9234-56789abcdef0");
var request = Guid.Parse("3456789a-bcde-4f01-a345-6789abcdef01");
var vectors = new List<object>();
foreach (var text in new[] { "Plain Q2", "Юникод Ελληνικά 日本語 😀", "quotes\" backslash\\ plus+ less< greater> amp&", "line\nreturn\rtab\tzero\0control\u0001separator\u2028\u2029" })
{
    var directory = @"C:\Own Q2\CaseSensitiveString\Юникод";
    var row = Activator.CreateInstance(entity)!;
    var values = new Dictionary<string, object> { ["Version"] = "external-chat-conditional-continuation-v1", ["Consumer"] = "development-chat", ["ProjectId"] = project, ["LinkId"] = link, ["SessionId"] = "ses_ownedQ2", ["Directory"] = directory, ["RequestId"] = request, ["NativeMessageId"] = "msg_tg_cont_" + request.ToString("N"), ["ExpectedIdleId"] = "msg_idleQ2", ["ExpectedAssistantId"] = "msg_assistantQ2", ["Text"] = text };
    foreach (var value in values) entity.GetProperty(value.Key)!.SetValue(row, value.Value);
    string[] tuple = ["external-chat-conditional-continuation-v1", "development-chat", project.ToString("D"), link.ToString("D"), "ses_ownedQ2", directory, request.ToString("D"), "msg_tg_cont_" + request.ToString("N"), "msg_idleQ2", "msg_assistantQ2", text];
    vectors.Add(new { tuple, serialized = JsonSerializer.Serialize(tuple), fingerprint = (string)fingerprint.Invoke(null, [row])! });
}
var paths = new List<object>();
foreach (var path in new[] { @"C:\Own Q2\Case\", @"c:/Own Q2/Юникод/", @"C:\", @"\\own-server\own-share\Case\" })
{
    var stored = (string)normalize.Invoke(null, [path])!;
    var projected = (string)normalize.Invoke(null, [stored])!;
    if (!StringComparer.Ordinal.Equals(stored, projected)) throw new Exception("Stored Normalize fixed-point unavailable; do not infer exact directory.");
    paths.Add(new { input = path, stored, projected, ordinalEqual = true });
}
File.WriteAllText(Path.Combine(output, "golden.json"), JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), vectors, paths, nativeCalls = 0, journalWrites = 0, actualG1Fingerprint = true }));
Console.WriteLine("PASS actual G1 .NET10 pure fingerprint/Normalize vectors: " + Path.GetFullPath(output));
