using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions.Transport;
using SessionManagement;

internal static class NativeInspection
{
    public static async Task Run(string directory, bool cleanup = false)
    {
        directory = Path.GetFullPath(directory);
        var allowed = Path.GetFullPath("artifacts/user-session-create") + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new Exception("Only owned fixture inspection allowed");
        var database = Path.Combine(directory, "test.db");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await db.OpenAsync(); using var command = db.CreateCommand(); command.CommandText = "SELECT RequestId, NativeId FROM user_chat_creations";
        using var reader = await command.ExecuteReaderAsync(); if (!await reader.ReadAsync()) throw new Exception("No owned creation");
        var request = Guid.Parse(reader.GetString(0)).ToString("D"); var pinned = reader.GetString(1);
        using var services = new ServiceCollection().AddSessionManagement(database).BuildServiceProvider();
        using var native = await services.GetRequiredService<ISessionTransport>().ConnectAsync(CancellationToken.None);
        var spec = await native.Client.GetFromJsonAsync<JsonObject>("openapi.json");
        var create = spec?["paths"]?["/api/session"]?["post"]?["requestBody"]?["content"]?["application/json"]?["schema"];
        var page = await native.Client.GetFromJsonAsync<JsonObject>("api/session?limit=100&order=desc");
        var owned = page?["data"]?.AsArray().Where(item => item?["metadata"]?["todograph"]?["createRequestId"]?.GetValue<string>() == request).Select(item => item!.DeepClone()).ToArray() ?? [];
        var result = new { native.Version, request, pinned, createSchema = create?.DeepClone(), owned };
        await File.WriteAllTextAsync(Path.Combine(directory, "native-inspection.json"), JsonSerializer.Serialize(result));
        Console.WriteLine(JsonSerializer.Serialize(result));
        if (cleanup)
        {
            foreach (var session in owned)
            {
                if (session["id"]?.GetValue<string>() != pinned || session["metadata"]?["ainbox"]?["createdBy"]?.GetValue<string>() != "todograph") throw new Exception("Owned empty fixture identity not confirmed");
                var messages = await native.Client.GetFromJsonAsync<JsonObject>("api/session/" + Uri.EscapeDataString(pinned) + "/message?limit=1&order=asc");
                if (messages?["data"] is not JsonArray { Count: 0 }) throw new Exception("Fixture is no longer empty; cleanup refused");
                using var deleted = await native.Client.DeleteAsync("api/session/" + Uri.EscapeDataString(pinned)); deleted.EnsureSuccessStatusCode();
                Console.WriteLine("Removed only this proven owned, empty native fixture: " + pinned);
            }
        }
    }
}
