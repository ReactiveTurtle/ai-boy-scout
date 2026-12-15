using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Inbox;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--contract", var contractOutput]) { await ResolutionScenario.Run(contractOutput); return; }
if (args is ["--verify-resolution", var resolutionOutput]) { await ResolutionScenario.Verify(resolutionOutput); return; }
if (args is ["--resolution-state", var stateOutput]) { await ReadResolution(stateOutput); return; }
if (args is not [var relativeOutput])
    throw new Exception("Use invoke-verify.ps1; pass a NEW evidence directory. GET only; does not resume/reply.");
var output = Path.GetFullPath(relativeOutput); if (Directory.Exists(output)) throw new Exception("Output must be new.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var token = deadline.Token;
using var owner = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
var state = await owner.GetFromJsonAsync<JsonObject>("/api/plugins/tasks/board/jira/monitor", token) ?? throw new Exception("Missing monitor");
var board = await owner.GetFromJsonAsync<JsonObject>("/api/plugins/tasks/board/status", token) ?? throw new Exception("Missing board");
var problem = state["monitor"]?["problem"] ?? throw new Exception("Monitor no longer blocked; no AInbox call.");
if (problem["decisionId"]?.GetValue<long>() != 1183074) throw new Exception("Expected addressed incident changed; no AInbox call.");
using var client = AInbox.Client(); // Original consumer identity; permissions remain enforced by AInbox.
client.Timeout = TimeSpan.FromSeconds(10); client.MaxResponseContentBufferSize = 1024 * 1024;
using var response = await client.GetAsync("v1/requests/1183074", token);
var result = new JsonObject { ["checkedAt"] = DateTimeOffset.UtcNow, ["requestId"] = 1183074, ["httpStatus"] = (int)response.StatusCode, ["readOnly"] = true, ["decisionAnswered"] = false, ["monitorChanged"] = false };
if (response.IsSuccessStatusCode)
{
    var request = await response.Content.ReadFromJsonAsync<JsonObject>(token) ?? throw new Exception("Missing addressed request");
    var source = board["legacyProjectId"]?.GetValue<string>();
    var expectedMessage = $"Проект {source}. Наблюдение остановлено: {problem["message"]?.GetValue<string>()}\n\nОткройте настройки Jira, исправьте подключение/доступ или восстановите исходный аккаунт. Затем продолжите тот же запрос, отложите либо отмените наблюдение. Новые права, смена аккаунта и удаление истории не разрешаются этим ответом.";
    var expectedOptions = JsonSerializer.SerializeToNode(new[] {
        new { id = "retry", label = "Подключение исправлено — продолжить", description = "Повторно проверить права/аккаунт и продолжить прежнее наблюдение; Jira не изменяется." },
        new { id = "defer", label = "Отложить", description = "Приостановить опрос и сохранить задачи/настройки." },
        new { id = "cancel", label = "Отменить наблюдение", description = "Остановить опрос без удаления накопленных задач." } });
    result["status"] = request["status"]?.DeepClone(); result["reply"] = request["reply"]?.DeepClone();
    result["externalId"] = request["externalId"]?.DeepClone(); result["createdAtMillis"] = request["createdAtMillis"]?.DeepClone();
    result["titleMatches"] = request["title"]?.GetValue<string>() == "Задачи Jira: требуется решение";
    result["messageMatches"] = request["message"]?.GetValue<string>() == expectedMessage;
    result["optionsMatch"] = JsonNode.DeepEquals(request["options"], expectedOptions);
    result["sessionIsNull"] = request["sessionId"] is null;
    // This owner's addressed workflow text, not credentials or the full inbox.
    result["storedTitle"] = request["title"]?.DeepClone(); result["storedMessage"] = request["message"]?.DeepClone(); result["storedOptions"] = request["options"]?.DeepClone();
}
Directory.CreateDirectory(output); var json = result.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), json, token); Console.WriteLine(json);

static async Task ReadResolution(string relativeOutput)
{
    var output = Path.GetFullPath(relativeOutput); if (Directory.Exists(output)) throw new Exception("Output must be new.");
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    using var client = AInbox.Client(); client.MaxResponseContentBufferSize = 1024 * 1024;
    var request = await client.GetFromJsonAsync<JsonObject>("v1/requests/1183074", deadline.Token) ?? throw new Exception("Missing original request");
    if (request["id"]?.GetValue<long>() != 1183074 || request["status"]?.GetValue<string>() != "applied" ||
        request["externalId"]?.GetValue<string>() != "tasks-monitor:37db93da01114b8fba22db7b003d91bb:988fc1a61f184513a7bd929a8d4c9635" ||
        request["reply"]?["optionId"]?.GetValue<string>() != "retry" || request["reply"]?["repliedAtMillis"]?.GetValue<long>() != 1796895142053)
        throw new Exception("Original resolution not confirmed; no reply or repair was sent.");
    var result = new JsonObject { ["passed"] = true, ["checkedAt"] = DateTimeOffset.UtcNow, ["requestId"] = 1183074,
        ["status"] = request["status"]!.DeepClone(), ["originalReplyUnchanged"] = true,
        ["reply"] = request["reply"]!.DeepClone(), ["resolvedAtMillis"] = request["resolvedAtMillis"]?.DeepClone(), ["agentSentNewReply"] = false };
    Directory.CreateDirectory(output); var json = result.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), json); Console.WriteLine(json);
}
