using System.Text.Json;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;

internal static class InstalledSelection
{
    public static async Task RunAsync(string mode, string output)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_UPDATE_SESSION"))) throw new Exception("Use lifecycle then verify locks.");
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        var path = Path.Combine(output, mode == "--capture-installed" ? "bindings-before.json" : "bindings-after.json");
        if (mode == "--capture-installed" && File.Exists(path)) throw new Exception("Do not overwrite the original binding baseline.");
        var database = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "todo-graph-v2", "todo-graph.db");
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand(); command.CommandText = "SELECT ProjectId, PluginId, Revision FROM project_application_launch_bindings ORDER BY ProjectId";
        var bindings = new List<Binding>(); await using (var reader = await command.ExecuteReaderAsync()) while (await reader.ReadAsync()) bindings.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
        var json = JsonSerializer.Serialize(bindings, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        await File.WriteAllTextAsync(path, json);
        if (mode == "--check-installed")
        {
            if (json != await File.ReadAllTextAsync(Path.Combine(output, "bindings-before.json"))) throw new Exception("Installed binding data changed; do not restore/overwrite user choices.");
            using var http = new HttpClient { BaseAddress = new("http://127.0.0.1:5207") };
            var projects = await http.GetFromJsonAsync<JsonElement>("/api/projects");
            foreach (var project in projects.EnumerateArray())
            {
                var id = project.GetProperty("id").GetString()!;
                var view = (await http.GetFromJsonAsync<TodoGraph.Api.Applications.ApplicationLaunchSelection>($"/api/projects/{id}/application-launch-provider"))!;
                var saved = bindings.SingleOrDefault(row => Guid.Parse(row.ProjectId) == Guid.Parse(id));
                if (view.PluginId != saved?.PluginId || view.Revision != (saved?.Revision ?? 0)) throw new Exception("Public selector differs from installed stored binding.");
                if (view.Providers.Count != 0) throw new Exception("Unexpected actual launch provider installed; do not mutate it for this proof.");
            }
            await File.WriteAllTextAsync(Path.Combine(output, "binding-installed-result.json"), JsonSerializer.Serialize(new { passed = true, readOnly = true, bindingRowsUnchanged = true, actualSelectorMatchesStorage = true, realLaunchChecked = false }));
        }
        Console.WriteLine("PASS read-only installed binding " + mode + ": " + output);
    }
    private sealed record Binding(string ProjectId, string PluginId, long Revision);
}
