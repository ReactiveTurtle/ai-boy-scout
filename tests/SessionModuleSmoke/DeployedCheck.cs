using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using ModuleContracts.Sessions;

internal static class DeployedCheck
{
    public static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
        (await http.GetAsync("/api/health", token)).EnsureSuccessStatusCode();
        var database = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "todo-graph.db");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(token);
        using var migrations = connection.CreateCommand();
        migrations.CommandText = "SELECT COUNT(*) FROM session_module_migrations";
        if (Convert.ToInt32(await migrations.ExecuteScalarAsync(token)) != 4) throw new Exception("Installed session migrations missing.");
        using var legacy = connection.CreateCommand(); legacy.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory";
        if (Convert.ToInt32(await legacy.ExecuteScalarAsync(token)) < 1) throw new Exception("Installed TodoGraph migrations missing.");
        var unknown = Guid.NewGuid();
        if ((await http.GetAsync($"/api/chats/{unknown}", token)).StatusCode != HttpStatusCode.NotFound ||
            (await http.GetAsync($"/api/chats/{unknown}/messages", token)).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Installed chat routes do not reject unknown ChatId.");
        using var chats = connection.CreateCommand(); chats.CommandText = "SELECT ChatId FROM chats LIMIT 1";
        if (await chats.ExecuteScalarAsync(token) is string value)
        {
            var id = Guid.Parse(value);
            var response = await http.GetAsync($"/api/chats/{id}", token);
            if (response.IsSuccessStatusCode)
            {
                if ((await response.Content.ReadFromJsonAsync<ChatInfo>(token))!.ChatId != id) throw new Exception("Installed ChatId mapping changed.");
                (await http.GetAsync($"/api/chats/{id}/messages?limit=1", token)).EnsureSuccessStatusCode();
                Console.WriteLine("PASS: installed registered ChatId read/messages through native backend.");
            }
            else if (response.StatusCode == HttpStatusCode.NotFound)
                Console.WriteLine("SKIP: sampled registered native chat no longer exists; ownership retained.");
            else response.EnsureSuccessStatusCode();
        }
        else Console.WriteLine("SKIP: installed registry is empty; no chat created for read-only verification.");
        Console.WriteLine("PASS: installed SessionManagement routes, separate migration history and legacy schema; DB opened read-only, no chats/prompts/tasks created or changed.");
    }
}
