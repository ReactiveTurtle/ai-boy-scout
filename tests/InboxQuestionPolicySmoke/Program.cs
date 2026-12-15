using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1 with a unique SessionId.");

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var token = timeout.Token;
using var transport = new QuestionTransport();
using var stageHttp = new HttpClient(transport, false);
var options = Options.Create(new OpenCodeServerOptions());
var stages = new OpenCodeSessionClient(stageHttp, options);
var executionId = Guid.NewGuid();

// Initial and continued Stage work/formatting preserve human question and approval gates.
foreach (int? sequence in new int?[] { null, 7 })
{
    var result = await stages.PromptStageAsync("ses_stage", Environment.CurrentDirectory, executionId,
        "fixture/model", null, "Keep configured approvals.", "Ask only the missing decision.", "", sequence, token);
    Check(result.UserPrompt == QuestionTransport.Question, "Stage Markdown/wording changed during result parsing.");
}

Check(transport.Prompts.Count == 4, "Expected work/result prompts for initial and continued turns.");
foreach (var prompt in transport.Prompts)
{
    var system = prompt.GetProperty("system").GetString()!;
    Check(system.Contains("feedback coordinator has been removed") && !system.Contains("Continuous process feedback"),
        "Stage initial/continued/formatting dispatch still advertises the removed feedback capability.");
    Check(system.Contains("saved stage instructions or completion criteria"), "Persisted old stages still require a retired handoff to complete.");
    Check(system.Contains(InboxQuestionInstructions.Content), "A question producer omitted the common Inbox policy.");
    Check(system.Contains("include this writing policy in its instructions") &&
        system.Contains("Proofread and correct grammar") && system.Contains("Preserve the exact meaning") &&
        system.Contains("Do not bury a numbered list inside one long paragraph") && system.Contains("mandatory approval checks") &&
        system.Contains("short plain text") && system.Contains("escape newlines inside string values"),
        "Question policy lost proofreading, Markdown, plain options, JSON or approval constraints.");
    if (system.Contains("TodoGraph Stage result contract"))
        Check(system.Contains("This turn is formatting only") && !system.Contains("call the OpenCode question tool"),
            "Formatting-only turn enabled interactive questions.");
}
Console.WriteLine("PASS: Stage questions/initial/continued/formatting prompts retain human gates and know that feedback is removed. No real model called.");

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

sealed class QuestionTransport : HttpMessageHandler
{
    public const string Question = "**Контекст:** порядок проверки ещё не выбран.\n\n1. Сначала браузерные проверки.\n2. Сначала локальный коммит.\n\n**Какой порядок выбрать?** Согласование обязательных проверок сохраняется.";
    public List<JsonElement> Prompts { get; } = [];
    private readonly Dictionary<string, List<object>> messages = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path is "/permission" or "/question") return Response(Array.Empty<object>());
        if (request.Method == HttpMethod.Get && path == "/session/status") return Response(new { });
        var sessionId = path.Split('/')[2];
        if (!messages.TryGetValue(sessionId, out var history)) messages[sessionId] = history = [];
        if (request.Method == HttpMethod.Get && path.EndsWith("/message")) return Response(history);
        if (request.Method != HttpMethod.Post || !path.EndsWith("/prompt_async"))
            throw new InvalidOperationException("Unexpected HTTP operation: " + request.Method + " " + path);
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var prompt = body.RootElement.Clone();
        Prompts.Add(prompt);
        var messageId = prompt.GetProperty("messageID").GetString()!;
        var system = prompt.TryGetProperty("system", out var instruction) ? instruction.GetString()! : "";
        var text = system.Contains("TodoGraph Stage result contract")
                ? JsonSerializer.Serialize(new { title = (string?)null, description = (string?)null, userPrompt = Question,
                    conclusion = "Требуется выбор человека.", repeatReason = (string?)null, taskNumber = (string?)null, parentBranch = (string?)null })
                : "Context investigated; a human decision remains necessary.";
        history.Add(new { info = new { id = messageId, role = "user" }, parts = prompt.GetProperty("parts") });
        history.Add(new { info = new { id = "answer_" + messageId, role = "assistant", parentID = messageId,
            finish = "stop", time = new { completed = 1 } }, parts = new[] { new { type = "text", text } } });
        return Response(new { });
    }

    private static HttpResponseMessage Response(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}
