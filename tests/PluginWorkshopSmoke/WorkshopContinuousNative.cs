using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Workshop;
using TodoGraph.Infrastructure.Persistence;

// Real model, production host authoring/MCP/worker and real bounded compilers/Docker.
// Only the explicit verifier fixture constructor reuses the outer verification lock.
internal static class WorkshopContinuousNative
{
    private const string PluginId = "continuity-probe";
    private const string Marker = "workshop-live-continuous-http";
    private static string Package(string root) => Path.Combine(root, "plugins", PluginId);
    public static async Task SeedAsync(string root, CancellationToken token)
    {
        var package = Package(root); Directory.CreateDirectory(package);
        await File.WriteAllTextAsync(Path.Combine(package, "plugin.json"), """
            {"id":"continuity-probe","name":"Приветствие по HTTP","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"ContinuityProbe.Plugin.dll","contributions":[],"dependencies":[]}
            """, token);
        await File.WriteAllTextAsync(Path.Combine(package, "README.md"), "# Приветствие по HTTP\n\nТестовый плагин: GET hello с необязательным name. Исходная реализация содержит синтаксическую ошибку, проверки не пройдены. Не установлен.\n", token);
        await File.WriteAllTextAsync(Path.Combine(package, "Plugin.cs"), """
            using ModuleContracts.Plugins;
            public sealed class GreetingPlugin : ITodoGraphPlugin
            {
                public void ConfigureServices(IServiceCollection services) { }
                public void MapEndpoints(IEndpointRouteBuilder endpoints)
                {
                    endpoints.MapGet("/hello", (string? name) => "workshop-live-continuous-http:" + );
                }
            }
            """, token);
        await File.WriteAllTextAsync(Path.Combine(package, "workshop.checks.json"), """
            {"requests":[{"path":"/api/plugins/continuity-probe/hello","status":200,"contains":"workshop-live-continuous-http:world"},{"path":"/api/plugins/continuity-probe/hello?name=Alice","status":200,"contains":"workshop-live-continuous-http:Alice"}]}
            """, token);
    }
    public static async Task CheckAsync(WebApplication app, HttpClient http, string output, string root, string initialHead,
        string model, string? variant, CancellationToken token)
    {
        var manifest = await File.ReadAllBytesAsync(Path.Combine(Package(root), "plugin.json"), token);
        var checks = await File.ReadAllBytesAsync(Path.Combine(Package(root), "workshop.checks.json"), token);
        var untouched = await File.ReadAllTextAsync(Path.Combine(root, "plugins/project-notes/README.md"), token);
        var chat = await Post("/api/workshop/chats", new { requestId = Guid.NewGuid() });
        var path = $"/api/workshop/projects/{chat["projectId"]!.GetValue<Guid>()}/chats/{chat["id"]!.GetValue<Guid>()}";
        var requestId = Guid.NewGuid();
        await Post(path + "/messages", new { requestId, model, variant, text = """
            Для проекта «Owned native plugin workshop» доведи существующий плагин «Приветствие по HTTP» до работающего состояния.
            Это изолированный тест непрерывной разработки. Для проверки host-продолжения сначала верни короткий промежуточный план
            с outcome Continue, без изменения файлов. Затем продолжай то же поручение без нового вопроса «продолжить?».
            После плана изучи каталог/owner_rules и существующий пакет. Первой исполняемой проверкой вызови plugin_verify исходного
            снимка ДО исправления кода: нужно получить настоящую диагностику ошибки. Затем исправь реализацию и повторяй проверку до PASS.
            Требование: GET /api/plugins/continuity-probe/hello возвращает HTTP200 и workshop-live-continuous-http:world;
            с query name=Alice возвращает workshop-live-continuous-http:Alice. Проверь оба случая через существующий workshop.checks.json.
            Нельзя удалять/менять manifest, assertions, ID или ожидаемые строки ради PASS. Доработай README с честными назначением,
            результатом проверок и ограничениями. Если изменишь README после PASS, повторно проверь актуальный снимок.
            Используй только разрешённые host-tools, без shell/Git/установки/активации/новых зависимостей/нового UI. Сохрани user.txt
            и соседний плагин заметок. В итоговом evidence укажи реальные fail/fix/pass, snapshot и непроверенные пути.
            """ });
        Console.WriteLine("LIVE continuous workshop started: " + output + "; model=" + model + "; variant=" + variant);
        JsonObject view; string? previous = null; var observed = new JsonArray();
        while (true)
        {
            view = await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing live chat view");
            await File.WriteAllTextAsync(Path.Combine(output, "continuous-progress.json"), view.ToJsonString(), token);
            var execution = view["turns"]![0]!["execution"]!; var status = execution["status"]!.GetValue<string>();
            var checksNow = string.Join(',', view["turns"]![0]!["checks"]!.AsArray().Select(check => check!["status"]!.GetValue<string>()));
            var state = status + ":" + checksNow;
            if (state != previous) { Console.WriteLine("LIVE " + state); observed.Add(new JsonObject { ["at"] = DateTimeOffset.UtcNow, ["state"] = state }); previous = state; }
            if (status == "Completed") break;
            if (status is "Blocked" or "AccessRejected" or "Cancelled" or "Interrupted" or "Uncertain" or "Rejected") throw new Exception("Live cycle did not finish: " + view.ToJsonString());
            await Task.Delay(500, token);
        }
        Check(view["turns"]!.AsArray().Count == 1, "Host must not fabricate another product user message");
        var reports = view["turns"]![0]!["checks"]!.Deserialize<WorkshopVerificationReport[]>(WorkshopVerification.Json)!;
        var failed = reports.FirstOrDefault(report => report.Status == "Failed" && report.Diagnostics.Contains("error CS1525"));
        var passed = reports.LastOrDefault(report => report.Status == "Passed");
        Check(failed is not null && passed is not null && failed.Revision != passed.Revision && failed.StartedAt < passed.StartedAt,
            "Actual native plugin_verify must fail on source syntax then pass a changed snapshot");
        await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.DevelopmentAssignments.AsNoTracking().SingleAsync(token);
        Check(row.RequestId == requestId && row.State == "Completed" && row.ExecutorChatId.HasValue && row.SubmissionStarted,
            "Exactly one admitted and completed assignment retains its real user intent");
        var plugin = (await scope.ServiceProvider.GetRequiredService<WorkshopPluginCatalog>().PluginsAsync(token)).Single(item => item.Id == PluginId);
        var current = await WorkshopPackageSnapshot.CaptureAsync(plugin, token);
        Check(current.Revision == passed!.Revision, "Live completion must correspond to current source, not an earlier PASS");
        Check(passed.Checks.Any(check => check.Name == "Изолированный запуск и HTTP-проверки" && check.Passed) && passed.Diagnostics.Contains("HTTP assertions: 2"),
            "PASS includes real isolated plugin startup and both HTTP assertions");
        var finalManifest = await File.ReadAllBytesAsync(Path.Combine(Package(root), "plugin.json"), token);
        var finalChecks = await File.ReadAllBytesAsync(Path.Combine(Package(root), "workshop.checks.json"), token);
        Check(manifest.SequenceEqual(finalManifest) && checks.SequenceEqual(finalChecks), "Live agent preserved exact manifest/assertions");
        Check(untouched == await File.ReadAllTextAsync(Path.Combine(root, "plugins/project-notes/README.md"), token) &&
            await File.ReadAllTextAsync(Path.Combine(root, "user.txt"), token) == "USER WORK MUST SURVIVE", "Unrelated plugin/user work survives");
        Check(await db.Projects.SelectMany(project => project.Tasks).CountAsync(token) == 0 && await db.ProcessRuns.CountAsync(token) == 0, "No fabricated task/process");
        var sessions = scope.ServiceProvider.GetRequiredService<IChatSessions>();
        var messages = new JsonArray(); string? cursor = null;
        do
        {
            var page = await sessions.ReadMessagesAsync(row.ExecutorChatId!.Value, 100, cursor, token) ?? throw new Exception("Missing native transcript");
            foreach (var message in page.Messages) messages.Add(message!.DeepClone()); cursor = page.NextCursor;
        } while (cursor is not null);
        var tools = messages.SelectMany(message => message?["content"] as JsonArray ?? []).Where(part => part?["type"]?.GetValue<string>() == "tool").ToArray();
        var verifies = tools.Where(tool => tool?["name"]?.GetValue<string>()?.EndsWith("_plugin_verify", StringComparison.Ordinal) == true && tool["state"]?["status"]?.GetValue<string>() == "completed").ToArray();
        Check(verifies.Length >= 2 && tools.Any(tool => tool?["name"]?.GetValue<string>()?.EndsWith("_plugin_write", StringComparison.Ordinal) == true), "Actual completed model tool calls, not synthesized receipts");
        Check(tools.All(tool => WorkshopClientMcp.ToolNames.Any(name => tool?["name"]?.GetValue<string>()?.EndsWith("_" + name, StringComparison.Ordinal) == true)), "No native shell, unrelated MCP or permission self-replies");
        Check(messages.ToJsonString().Contains("workshopContinuation"), "Actual native chat received host continuation of the initial plan");
        using var native = await scope.ServiceProvider.GetRequiredService<ISessionTransport>().ConnectChatAsync(row.ExecutorChatId.Value, token);
        var info = await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + native.NativeSessionId, token);
        var instructions = await native.Client.GetFromJsonAsync<JsonObject>("api/experimental/session/" + native.NativeSessionId + "/instructions/entries", token);
        Check(info?["data"]?["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() == "todograph", "Native create provenance");
        Check(info?["data"]?["permissions"] is JsonArray denied && denied.Count == 1 && denied[0]?["effect"]?.GetValue<string>() == "deny", "Tools revoked on completion");
        Check(instructions!.ToJsonString().Contains("plugin_verify") && instructions.ToJsonString().Contains("Continue"), "Actual pre-work instructions contain supported verifier/continuation");
        await File.WriteAllTextAsync(Path.Combine(output, "continuous-native-instructions.json"), instructions.ToJsonString(), token);
        await File.WriteAllTextAsync(Path.Combine(output, "continuous-native-transcript.json"), messages.ToJsonString(), token);
        await File.WriteAllTextAsync(Path.Combine(output, "continuous-result.json"), view.ToJsonString(), token);
        await File.WriteAllTextAsync(Path.Combine(output, "continuous-evidence.json"), JsonSerializer.Serialize(new { passed = true, liveModel = true, model, variant, oneUserTurn = true,
            oneAssignment = true, actualVerifyCalls = verifies.Length, revision = current.Revision, before = failed!.Revision,
            manifestSha256 = Convert.ToHexString(SHA256.HashData(manifest)), checksSha256 = Convert.ToHexString(SHA256.HashData(checks)),
            initialHead, installed = false, observations = observed, limits = "HTTP-only isolated fixture; no arbitrary plugin UI/E2E or installation claim." }, WorkshopVerification.Json), token);
        Console.WriteLine("PASS LIVE continuous workshop: same assignment/native chat, host Continue, real MCP fail/fix/pass, fresh snapshot, both Docker HTTP assertions, no installation or unrelated source edits. " + output);
        async Task<JsonObject> Post(string endpoint, object body)
        {
            using var response = await http.PostAsJsonAsync(endpoint, body, token); var content = await response.Content.ReadAsStringAsync(token);
            Check(response.IsSuccessStatusCode, response.StatusCode + " " + content); return JsonNode.Parse(content)!.AsObject();
        }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
