using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using TodoGraph.TasksPlugin;

static class LiveSprints
{
    internal static async Task Run(string[] args)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || args.Length != 3 || !Guid.TryParse(args[1], out var project)) throw new Exception("Use invoke-verify: --live-sprints exact-project NEW-output");
        var output = Path.GetFullPath(args[2]); if (Directory.Exists(output)) throw new Exception("Use NEW output");
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15) };
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(40)); var token = budget.Token;
        var path = $"http://127.0.0.1:5207/api/plugins/tasks/projects/{project}/jira";
        var config = await http.GetFromJsonAsync(path, TaskJson.Default.JiraView, token) ?? throw new Exception("Missing owner config");
        var view = await http.GetFromJsonAsync(path + "/monitor", TaskJson.Default.MonitorView, token) ?? throw new Exception("Missing owner state");
        if (config.BaseUrl != "https://jira.travelline.ru" || config.TokenSource != "environment" || view.Monitor?.Account is not { } expected || expected.BaseUrl != config.BaseUrl) throw new Exception("Exact environment connection/pin not confirmed; no upstream request");
        var secret = Environment.GetEnvironmentVariable("JIRA_TOKEN") ?? Environment.GetEnvironmentVariable("JIRA_TOKEN", EnvironmentVariableTarget.User) ?? throw new Exception("No environment token");
        var configuration = new ConfigurationManager { ["JIRA_BASE_URL"] = config.BaseUrl, ["JIRA_TOKEN"] = secret, ["Plugins:DataDirectory"] = Path.Combine(output, "owned-test-data") };
        using var gate = new JiraReadGate();
        var settings = new JiraSettings(new TaskStore(configuration), configuration, new EphemeralDataProtectionProvider(), http, gate);
        var reader = new JiraSource(settings, gate, http);
        var sample = view.Monitor.Items.OrderBy(row => row.Issue.Status == "Coding" ? 0 : row.Issue.Status == "Code Review" ? 1 : 2).Take(6).Select(row => row.Issue.Id).ToArray();
        var result = await reader.Tracked(project, expected, sample, token);
        if (result.Items.Count != sample.Length || result.Items.Any(row => row.Sprints is not { Error: null })) throw new Exception("Live production reader sprint shape/completeness not confirmed");
        var evidence = new { passed = true, realJira = true, productionReader = true, jiraWrites = false, monitorChanged = false, decisionAnswered = false,
            observedAt = result.ObservedAt, issues = result.Items.Select(row => new { row.Id, row.Key, row.Sprints }) };
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine($"PASS real Jira production reader: {result.Items.Count} pinned known issues, {result.Items.Sum(row => row.Sprints!.Items.Count)} sprint memberships; no monitor/decision/Jira writes. {output}");
    }
}
