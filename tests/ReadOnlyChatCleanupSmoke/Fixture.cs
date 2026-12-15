using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;

// Only this executable's loopback HTTP server and newly created SQLite registry.
// No native process discovery, auth registration, live model, user DB or plugins.
sealed class Fixture : IAsyncDisposable
{
    public const string NativeId = "ses_owned_cleanup_fixture";
    private readonly WebApplication app;
    private readonly string database;
    private HttpClient client = null!;
    public ReadOnlyChatRunRequest Request = null!;
    public string NativeDirectory, ReportedNativeId = NativeId;
    public string? Instructions;
    public JsonObject Model = new() { ["providerID"] = "fixture", ["id"] = "model", ["variant"] = "high" };
    public JsonArray Permissions = new(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "deny" });
    public JsonArray Messages = [], Queue = [];
    public JsonObject? LastPrompt;
    public int Creates, Prompts, Interrupts, Connects, ModelWrites, InstructionWrites;
    public bool FailPrompt, HoldPrompt, HoldInterrupt, FailInterrupt, CompletePrompt, FailInbox;
    public readonly TaskCompletionSource PromptEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource InterruptEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource ReleaseInterrupt = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Fixture(string directory)
    {
        Directory.CreateDirectory(directory); NativeDirectory = directory; database = Path.Combine(directory, "registry.db");
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSessionManagement(database);
        builder.Services.AddSingleton<ISessionBackend>(new Backend(this));
        builder.Services.AddSingleton<ISessionTransport>(new Transport(this));
        app = builder.Build();
        app.MapPost("/api/session", () => { Interlocked.Increment(ref Creates); return Results.Json(new { data = Session() }); });
        app.MapGet("/api/session/{id}", (string id) => id == NativeId ? Results.Json(new { data = Session() }) : Results.NotFound());
        app.MapGet("/api/session/{id}/message", (string id) => id == NativeId ? Results.Json(new { data = Messages.DeepClone(), cursor = new { } }) : Results.NotFound());
        app.MapGet("/api/session/{id}/inbox", (string id) => id != NativeId ? Results.NotFound() :
            FailInbox ? Results.StatusCode(503) : Results.Json(new { data = Queue.DeepClone() }));
        app.MapGet("/api/experimental/session/{id}/instructions/entries", (string id) => id == NativeId ? Results.Json(new
        { data = Instructions is null ? new JsonArray() : new JsonArray(new JsonObject { ["key"] = Request.InstructionKey, ["value"] = Instructions }) }) : Results.NotFound());
        app.MapPost("/api/session/{id}/model", async (string id, HttpRequest http) =>
        {
            RequireId(id); Model = (await http.ReadFromJsonAsync<JsonObject>())!["model"]!.DeepClone().AsObject();
            Interlocked.Increment(ref ModelWrites); return Results.Ok();
        });
        app.MapPut("/api/experimental/session/{id}/instructions/entries/{key}", async (string id, string key, HttpRequest http) =>
        {
            RequireId(id); if (key != Request.InstructionKey) throw new Exception("Changed instruction key");
            Instructions = (await http.ReadFromJsonAsync<JsonObject>())!["value"]!.GetValue<string>();
            Interlocked.Increment(ref InstructionWrites); return Results.Ok();
        });
        app.MapPost("/api/session/{id}/prompt", async (string id, HttpContext context) =>
        {
            RequireId(id); Interlocked.Increment(ref Prompts);
            LastPrompt = (await context.Request.ReadFromJsonAsync<JsonObject>())!;
            if (!FailPrompt) { Seed(); if (CompletePrompt) AddAnswer(); }
            PromptEntered.TrySetResult();
            if (HoldPrompt)
            {
                try { await Task.Delay(Timeout.Infinite, context.RequestAborted); }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            }
            return FailPrompt ? Results.StatusCode(503) : Results.Ok();
        });
        app.MapPost("/api/session/{id}/interrupt", async (string id, HttpContext context) =>
        {
            RequireId(id);
            if (context.Request.QueryString.Value != "?resume=false" || context.Request.ContentLength is > 0)
                throw new Exception("Cleanup must use exact interrupt?resume=false, no replacement prompt/resume");
            Interlocked.Increment(ref Interrupts); InterruptEntered.TrySetResult();
            if (HoldInterrupt) await ReleaseInterrupt.Task.WaitAsync(context.RequestAborted);
            return FailInterrupt ? Results.Json(new { error = "PRIVATE_PROVIDER_DETAIL " + NativeId }, statusCode: 503) : Results.Ok();
        });
    }
    public static async Task<Fixture> CreateAsync(string directory, CancellationToken token)
    {
        var fixture = new Fixture(directory);
        try
        {
            await fixture.app.Services.InitializeSessionManagementAsync(token); await fixture.app.StartAsync(token);
            fixture.client = new HttpClient { BaseAddress = new(fixture.app.Urls.Single()) };
            var chat = await fixture.app.Services.GetRequiredService<IChatSessions>().CreateAsync(new("Own cleanup fixture", directory, null), token);
            fixture.Request = new(chat.ChatId, directory, "repository-review-contract", "Exact historical instructions\r\nНе изменять.",
                "historical_input_id", "Exact historical context\r\nНе изменять.", "fixture/model", "high", true);
            return fixture;
        }
        catch { await fixture.DisposeAsync(); throw; }
    }
    public async Task<string> Run(ReadOnlyChatRunRequest request, Func<Task> before, Func<Task> guard, CancellationToken token)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IReadOnlyChatRuns>().RunAsync(request, before, guard, token);
    }
    public void Seed(bool queued = false)
    {
        Instructions = Request.Instructions;
        Messages.Clear(); Queue.Clear();
        if (queued) Queue.Add(new JsonObject { ["type"] = "user", ["id"] = Request.InputId, ["payload"] = new JsonObject { ["text"] = Request.Context } });
        else Messages.Add(new JsonObject { ["type"] = "user", ["id"] = Request.InputId, ["text"] = Request.Context });
    }
    public void AddAnswer(bool error = false) => Messages.Add(new JsonObject
    {
        ["type"] = "assistant", ["error"] = error ? "fixture model error" : null,
        ["time"] = new JsonObject { ["completed"] = 1 },
        ["content"] = new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = "commentary, not answer", ["native"] = new JsonObject { ["phase"] = "commentary" } },
            new JsonObject { ["type"] = "text", ["text"] = "final answer", ["native"] = new JsonObject { ["phase"] = "final_answer" } })
    });
    private JsonObject Session() => new()
    {
        ["id"] = ReportedNativeId, ["title"] = "Own cleanup fixture", ["location"] = new JsonObject { ["directory"] = NativeDirectory },
        ["permissions"] = Permissions.DeepClone(), ["model"] = Model.DeepClone()
    };
    private static void RequireId(string id) { if (id != NativeId) throw new Exception("Foreign native ID"); }
    public async ValueTask DisposeAsync()
    {
        ReleaseInterrupt.TrySetResult(); client?.Dispose();
        await app.StopAsync(CancellationToken.None); await app.DisposeAsync();
    }
    private sealed class Backend(Fixture fixture) : ISessionBackend
    {
        public async Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
        {
            using var response = await fixture.client.PostAsJsonAsync("api/session", payload, token); response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!.DeepClone().AsObject();
        }
        public async Task<JsonObject?> ReadAsync(string nativeSessionId, CancellationToken token) =>
            (await fixture.client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(nativeSessionId), token))?["data"]?.DeepClone().AsObject();
        public Task<JsonObject?> ReadMessagesAsync(string nativeSessionId, int limit, string? cursor, CancellationToken token) =>
            fixture.client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(nativeSessionId) + "/message?limit=" + limit, token);
    }
    private sealed class Transport(Fixture fixture) : ISessionTransport
    {
        public string RegistrationPath => throw new InvalidOperationException("No native registration file in fixture");
        public Uri RegisteredAddress() => fixture.client.BaseAddress!;
        public Task<INativeSessionConnection> ConnectAsync(CancellationToken token) => throw new Exception("Unregistered provider fallback");
        public HttpMessageHandler CreateProtocolHandler() => throw new Exception("Legacy provider fallback");
        public async Task<IRegisteredChatConnection> ConnectChatAsync(Guid chatId, CancellationToken token)
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture.database, Mode = SqliteOpenMode.ReadOnly }.ToString());
            await db.OpenAsync(token); using var command = db.CreateCommand();
            command.CommandText = "SELECT OpenCodeSessionId FROM chats WHERE ChatId=$id";
            command.Parameters.AddWithValue("$id", chatId.ToString().ToUpperInvariant());
            var nativeId = (string?)await command.ExecuteScalarAsync(token) ?? throw new KeyNotFoundException("Unregistered fixture chat");
            Interlocked.Increment(ref fixture.Connects);
            return new Connection(chatId, nativeId, new HttpClient { BaseAddress = fixture.client.BaseAddress });
        }
    }
    private sealed class Connection(Guid chatId, string nativeId, HttpClient client) : IRegisteredChatConnection
    {
        public Guid ChatId => chatId;
        public string NativeSessionId => nativeId;
        public HttpClient Client => client;
        public string Version => "controlled-fixture";
        public int ProcessId => Environment.ProcessId;
        public void Dispose() => client.Dispose();
    }
}
