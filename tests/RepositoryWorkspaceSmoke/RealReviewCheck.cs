using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using Microsoft.Data.Sqlite;
using TodoGraph.GitChangesPlugin;

internal static class RealReviewCheck
{
    public static async Task InspectAsync(string output, CancellationToken token)
    {
        await using var provider = new ServiceCollection().AddLogging().AddSessionManagement(Path.Combine(output, "native-session.db")).BuildServiceProvider();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(output, "native-session.db"), Mode = SqliteOpenMode.ReadOnly }.ToString());
        await db.OpenAsync(token); using var command = db.CreateCommand(); command.CommandText = "SELECT ChatId FROM chats";
        var chatId = Guid.Parse((string)(await command.ExecuteScalarAsync(token))!);
        using var native = await provider.GetRequiredService<ISessionTransport>().ConnectChatAsync(chatId, token);
        var pages = new List<JsonObject>(); string? cursor = null;
        for (var i = 0; i < 4; i++)
        {
            var page = (await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + native.NativeSessionId + "/message?limit=100" +
                (cursor is null ? "&order=asc" : "&cursor=" + Uri.EscapeDataString(cursor)), token))!;
            pages.Add(page); cursor = page["cursor"]?["next"]?.GetValue<string>();
            Console.WriteLine($"Native page {i}: {page["data"]!.AsArray().Count} messages; types {string.Join(',', page["data"]!.AsArray().Select(x => x?["type"]?.GetValue<string>()))}; next={cursor is not null}");
            if (cursor is null) break;
        }
        await File.WriteAllTextAsync(Path.Combine(output, "native-inspection.json"), JsonSerializer.Serialize(pages), token);
    }
    public static async Task RunAsync(string output, string? selectedModel, CancellationToken token)
    {
        var services = new ServiceCollection().AddLogging().AddSessionManagement(Path.Combine(output, "native-session.db"));
        await using var provider = services.BuildServiceProvider();
        await provider.InitializeSessionManagementAsync(token);
        var transport = provider.GetRequiredService<ISessionTransport>();
        using var host = await transport.ConnectAsync(token);
        var model = selectedModel;
        if (model is null)
        {
            var modelInfo = (await host.Client.GetFromJsonAsync<JsonObject>("api/model/default", token))?["data"] ?? throw new Exception("Default native model unavailable");
            model = modelInfo["providerID"]!.GetValue<string>() + "/" + modelInfo["id"]!.GetValue<string>();
        }
        var chat = await provider.GetRequiredService<IChatSessions>().CreateAsync(new("Git-first review · isolated real-model fixture", output, null), token);
        var comment = Guid.NewGuid(); var item = Guid.NewGuid();
        var context = JsonSerializer.Serialize(new { commentId = comment, original = new { text = "Почему значение изменено с 1 на 2? Предложи минимальную проверку. Код не меняй.",
            target = new { path = "fixture.ts", comparison = "Unstaged", line = new { side = "New", number = 1, text = "export const value = 2;" } },
            patch = "diff --git a/fixture.ts b/fixture.ts\n--- a/fixture.ts\n+++ b/fixture.ts\n@@ -1 +1 @@\n-export const value = 1;\n+export const value = 2;\n" },
            current = new { state = "Ready", capturedAt = DateTimeOffset.UtcNow }, applicability = "NotConfirmed", worktreeAddress = output });
        await File.WriteAllTextAsync(Path.Combine(output, "native-input.json"), JsonSerializer.Serialize(new { chat.ChatId, item, comment, model, context }), token);
        var answer = await Run(maySubmit: true);
        var replay = await Run(maySubmit: false);
        if (answer != replay || answer.CommentId != comment || string.IsNullOrWhiteSpace(answer.Reply)) throw new Exception("Real model result/replay failed");
        using var native = await transport.ConnectChatAsync(chat.ChatId, token);
        var info = (await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + native.NativeSessionId, token))!["data"]!;
        if (info["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() != "todograph") throw new Exception("Missing native create provenance");
        await File.WriteAllTextAsync(Path.Combine(output, "native-result.json"), JsonSerializer.Serialize(new { passed = true, chat.ChatId, model, answer, denyAll = true, sameInputRecovered = true }), token);
        // Keep this owned fixture chat and its registry as evidence; never delete another session.
        Console.WriteLine($"PASS: real V2 model {model}, read-back contract, deny-all, native create provenance and saved-answer recovery. Chat {chat.ChatId}; evidence {output}");

        async Task<RepositoryReviewAnswer> Run(bool maySubmit)
        {
            await using var scope = provider.CreateAsyncScope();
            var text = await scope.ServiceProvider.GetRequiredService<IReadOnlyChatRuns>().RunAsync(new(chat.ChatId, output, "worktree-review",
                RepositoryReviewAgent.InstructionsFor(context), "msg_worktree_review_" + item.ToString("N"), context, model!, null, maySubmit) { InterruptOnFailure = true },
                () => Task.CompletedTask, () => Task.CompletedTask, token);
            return RepositoryReviewAgent.Parse(text, comment);
        }
    }
}
