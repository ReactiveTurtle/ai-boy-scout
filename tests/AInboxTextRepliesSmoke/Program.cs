using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var output = Path.GetFullPath(Path.Combine("artifacts", "ainbox-text-replies", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
await using var app = builder.Build();
var requestState = new InboxTextRequestDetails(17, "owned:request", "Исходный вопрос", "Что разрешить для выбранного проекта?", "pending", null);
var requests = new List<string>(); var failure = 0;
app.MapGet("/v1/text-requests/{id:long}", (long id) => { requests.Add("GET:" + id); return failure != 0 ? Results.StatusCode(failure) : id != requestState.Id ? Results.NotFound() : Results.Ok(requestState); });
app.MapPost("/v1/text-requests/{id:long}/reply", async Task<IResult> (long id, HttpContext context) =>
{
    requests.Add("POST:" + id); if (failure != 0) return Results.StatusCode(failure);
    var body = await context.Request.ReadFromJsonAsync<JsonElement>(); var text = body.GetProperty("text").GetString()!;
    if (id != requestState.Id) return Results.NotFound();
    if (requestState.Reply is { } prior && prior.Text != text) return Results.Conflict();
    requestState = requestState with { Status = "answered", Reply = new(text, "consumerApi") }; return Results.Ok(requestState);
});
await app.StartAsync();
IInboxTextRequestReplies client = new AInboxTextRequestReplies(() => new HttpClient { BaseAddress = new(app.Urls.Single()) });
Check(await client.GetAsync(17, default) == requestState, "Addressed question changed");
var receipt = await client.ReplyAsync(17, "Отложить и сохранить контекст", default);
Check(receipt.Id == 17 && receipt.ExternalId == "owned:request" && receipt.Reply is { Text: "Отложить и сохранить контекст", Channel: "consumerApi" }, "Wrong reply wire contract");
Check(await client.ReplyAsync(17, receipt.Reply!.Text, default) == receipt, "Exact repeat lost same addressed receipt");
await Refuses(() => client.ReplyAsync(17, "Другой ответ", default), HttpStatusCode.Conflict);
foreach (var code in new[] { 403, 503 }) { failure = code; await Refuses(() => client.GetAsync(17, default), (HttpStatusCode)code); await Refuses(() => client.ReplyAsync(17, "same", default), (HttpStatusCode)code); }
failure = 0;
var before = requests.Count;
foreach (var text in new[] { "", "\0", new string('я', 8001) }) { try { await client.ReplyAsync(17, text, default); throw new Exception("Invalid text accepted"); } catch (ArgumentException) { } }
try { await client.GetAsync(0, default); throw new Exception("Invalid id accepted"); } catch (ArgumentException) { }
Check(requests.Count == before, "Validation sent a request");
using (var cancelled = new CancellationTokenSource()) { cancelled.Cancel(); try { await client.GetAsync(17, cancelled.Token); throw new Exception("Cancelled GET accepted"); } catch (OperationCanceledException) { } }
requestState = requestState with { Reply = new("Ответ из Telegram", "telegram") };
Check((await client.GetAsync(17, default)).Reply?.Channel == "telegram", "Remote answer not reflected");
await app.StopAsync();
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualHttpAdapter = true, addressedReadReply = true,
    sameReceipt = true, remoteReply = true, deniedAndConflictAndUnavailable = true, localValidation = true, cancellation = true, realAInboxUsed = false }));
Console.WriteLine("PASS AInbox addressed read/reply HTTP consumer: " + output);
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task Refuses(Func<Task<InboxTextRequestDetails>> call, HttpStatusCode expected) { try { await call(); } catch (HttpRequestException error) when (error.StatusCode == expected) { return; } throw new Exception("Expected HTTP " + expected); }
