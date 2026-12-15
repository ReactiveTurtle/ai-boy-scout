using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Data.Sqlite;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "app-host-smoke", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
var dll = Path.GetFullPath(Path.Combine("src", "AppHost", "bin", configuration, "net10.0", "TodoGraph.Api.dll"));
using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
var database = Path.Combine(root, "test.db");
var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
start.ArgumentList.Add(dll); start.ArgumentList.Add("--urls"); start.ArgumentList.Add("http://127.0.0.1:" + port);
start.ArgumentList.Add("--contentRoot"); start.ArgumentList.Add(root);
start.Environment["TODO_GRAPH_DB"] = database;
start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
using var host = Process.Start(start)!;
var stdout = host.StandardOutput.ReadToEndAsync(); var stderr = host.StandardError.ReadToEndAsync();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
try
{
    using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(2) };
    var ready = false;
    while (!timeout.IsCancellationRequested && !host.HasExited)
    {
        try { ready = (await http.GetAsync("/api/health", timeout.Token)).IsSuccessStatusCode; } catch (HttpRequestException) { }
        catch (TaskCanceledException) when (!timeout.IsCancellationRequested) { } // Startup migrations may outlast one health request.
        if (ready) break;
        await Task.Delay(100, timeout.Token);
    }
    if (!ready) throw new Exception("External host did not become ready.");
    using var health = JsonDocument.Parse(await http.GetStringAsync("/api/health", timeout.Token));
    Check(health.RootElement.GetProperty("status").GetString() == "ok", "health failed");
    var html = await http.GetStringAsync("/", timeout.Token);
    Check(html.Contains("<app-root", StringComparison.Ordinal) && html.Contains("main-", StringComparison.Ordinal), "host did not publish the TodoGraph UI at the root");
    Check((await http.GetAsync("/feedback", timeout.Token)).IsSuccessStatusCode, "SPA fallback missing");
    using var catalog = JsonDocument.Parse(await http.GetStringAsync("/api/processes", timeout.Token));
    Check(catalog.RootElement.GetArrayLength() > 0, "TodoGraph module routes/seeder missing");
    var processId = catalog.RootElement[0].GetProperty("id").GetString();
    foreach (var path in new[] { $"/api/processes/{processId}/feedback", $"/api/processes/{processId}/feedback/history",
        $"/api/processes/{processId}/feedback/recovery", "/api/inbox/retired/feedback" })
    {
        Check((await http.GetAsync(path, timeout.Token)).StatusCode == HttpStatusCode.NotFound, "Retired API still handles GET: " + path);
        Check((await http.PostAsync(path, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), timeout.Token)).StatusCode == HttpStatusCode.NotFound, "Retired API still handles POST: " + path);
    }
    Check((await http.GetAsync("/api/chats/" + Guid.NewGuid(), timeout.Token)).StatusCode == HttpStatusCode.NotFound, "SessionManagement routes missing or unknown chat accepted");
    foreach (var name in new[] { "gitlab", "vk", "telegram", "materials" })
    {
        using var retired = await http.GetAsync("/api/settings/" + name, timeout.Token);
        Check(retired.Content.Headers.ContentType?.MediaType != "application/json", "Retired settings API still returns JSON: " + name);
        using var write = await http.PutAsync("/api/settings/" + name, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), timeout.Token);
        Check(write.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, "Retired settings API still handles PUT: " + name);
    }
    var moduleAssembly = typeof(TodoGraph.Api.TodoGraphModule).Assembly;
    foreach (var type in new[] { "Feedback.ProcessFeedbackCoordinator", "Feedback.ProcessFeedbackWorker", "Feedback.FeedbackStatusObserverWorker",
        "Feedback.Recovery.ProcessRecoverySchedulerWorker", "Feedback.Recovery.ProcessRecoveryRepairWorker", "TaskAnalysis.TaskAnalysisHandoffWorker",
        "Applications.ApplicationLaunchExecutor", "Endpoints.ProcessFeedbackEndpoints", "Endpoints.InboxFeedbackEndpoints" })
        Check(moduleAssembly.GetType("TodoGraph.Api." + type) is null, "Retired runtime implementation is still shipped: " + type);
    foreach (var type in new[] { "Endpoints.GitLabSettingsEndpoints", "Endpoints.VkSettingsEndpoints", "Endpoints.TelegramSettingsEndpoints", "Vk.VkSettingsService", "Telegram.TelegramSettingsService" })
        Check(moduleAssembly.GetType("TodoGraph.Api." + type) is null, "Retired settings implementation is still shipped: " + type);
    var missingTask = $"/api/projects/{Guid.NewGuid()}/tasks/{Guid.NewGuid()}/git";
    Check((await http.GetAsync(missingTask, timeout.Token)).StatusCode == HttpStatusCode.NotFound &&
        (await http.GetAsync(missingTask + "/diff", timeout.Token)).StatusCode == HttpStatusCode.NotFound &&
         (await http.GetAsync(missingTask + "/registry", timeout.Token)).StatusCode == HttpStatusCode.NotFound &&
          (await http.GetAsync(missingTask + "/comments", timeout.Token)).StatusCode == HttpStatusCode.NotFound &&
          (await http.GetAsync(missingTask + "/comments/review-submissions/" + Guid.NewGuid(), timeout.Token)).StatusCode == HttpStatusCode.NotFound &&
        (await http.GetAsync(missingTask + "/creations", timeout.Token)).StatusCode == HttpStatusCode.NotFound,
         "Git task facade must resolve the independent GitWorkspaces services and retain task ownership checks");
    var missingRepository = $"/api/projects/{Guid.NewGuid()}/git";
    Check((await http.GetAsync(missingRepository + "/changes?directory=" + Uri.EscapeDataString(root) + "&comparison=Unstaged", timeout.Token)).StatusCode == HttpStatusCode.NotFound &&
          (await http.GetAsync(missingRepository + "/review/comments?directory=" + Uri.EscapeDataString(root), timeout.Token)).StatusCode == HttpStatusCode.NotFound,
          "Repository Git/review routes must resolve production dependencies and retain project ownership");
    using var connection = new SqliteConnection("Data Source=" + database);
    await connection.OpenAsync(timeout.Token);
    using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM chats";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 0, "host created unrequested native chats");
    command.CommandText = "SELECT COUNT(*) FROM git_workspace_connections";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 0, "host invented unrequested Git connections");
    command.CommandText = "SELECT COUNT(*) FROM git_workspace_module_migrations";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 2, "GitWorkspaces own migrations were not applied exactly once");
    command.CommandText = "SELECT COUNT(*) FROM git_workspace_creations";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 0, "host invented unrequested Git creation intents");
    command.CommandText = "SELECT COUNT(*) FROM task_file_comments";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 0, "host invented unrequested file comments");
    command.CommandText = "SELECT COUNT(*) FROM task_file_review_submissions";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 0, "host invented unrequested file-review submissions");
    command.CommandText = "SELECT COUNT(*) FROM repository_review_comments";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 0, "host invented repository comments");
    command.CommandText = "SELECT COUNT(*) FROM repository_review_jobs";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 0, "host invented repository review jobs");
    command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND (name LIKE 'process_feedback%' OR name LIKE 'process_recovery%' OR name IN ('blocked_repair_reviews','stage_scripts_preparations','application_panel_preparations'))";
    Check(Convert.ToInt32(await command.ExecuteScalarAsync(timeout.Token)) == 0, "Retired self-improvement schema is still installed");
    Console.WriteLine("PASS: real external AppHost process, isolated DB/port, both module migrations, health, TodoGraph catalog/seeding/UI/SPA and SessionManagement routes; no user DB mutation or chat creation.");
    Console.WriteLine("Evidence: " + root);
}
finally
{
    if (!host.HasExited) host.Kill(entireProcessTree: true); // Only the exact child process created above.
    await host.WaitForExitAsync();
    await File.WriteAllTextAsync(Path.Combine(root, "stdout.log"), await stdout);
    await File.WriteAllTextAsync(Path.Combine(root, "stderr.log"), await stderr);
}
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
