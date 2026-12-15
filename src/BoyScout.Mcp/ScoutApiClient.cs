using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol;

namespace BoyScout.Mcp;

// Transport only: the plugin owns all reports, validation, history and background work.
public sealed class ScoutApiClient : IDisposable
{
    private readonly HttpClient http;
    public ScoutApiClient()
    {
        var uri = new Uri(Environment.GetEnvironmentVariable("BOY_SCOUT_API_URL") ?? "http://127.0.0.1:5207");
        if (!uri.IsLoopback || uri.Scheme != "http" || uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("BOY_SCOUT_API_URL must be a loopback HTTP origin, for example http://127.0.0.1:5207.");
        http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(35) };
    }
    public void Dispose() => http.Dispose();
    private async Task<JsonNode> Read(string path, CancellationToken token)
    {
        try
        {
            using var response = await http.GetAsync(path, token); var text = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode) throw new ApiFailure(response.StatusCode, text);
            return JsonNode.Parse(text) ?? throw new McpException("TodoGraph returned no JSON. No data was fabricated.");
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { throw new McpException("TodoGraph/Boy Scout API is unavailable. Restore the application/plugin connection and retry reading. Nothing was written to a legacy database. " + error.Message); }
    }
    private static string PathFor(string project, string path) => $"/api/plugins/boy-scout/projects/{project}/{path}";
    private async Task<JsonArray> Projects(CancellationToken token) => (await Read("/api/projects", token)).AsArray();
    private async Task<string> Resolve(string directory, CancellationToken token)
    {
        var projects = await Projects(token);
        var exact = projects.Where(row => row?["fullPath"] is not null && Same(row["fullPath"]!.GetValue<string>(), directory)).ToArray();
        if (exact.Length == 1) return exact[0]!["id"]!.GetValue<string>();
        var matches = new List<string>();
        foreach (var project in projects)
        {
            var id = project!["id"]!.GetValue<string>();
            try { await Read(PathFor(id, "context?directory=" + Uri.EscapeDataString(directory)), token); matches.Add(id); }
            catch (ApiFailure error) when (error.Status is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound) { }
        }
        return matches.Count == 1 ? matches[0] : throw new McpException("Project/worktree is unknown, ambiguous or Boy Scout is disabled. Register/select its project in TodoGraph and enable the plugin; do not substitute another project.");
    }
    public async Task<string> Add(string directory, string title, string observation, string? location, string? impact, string? action, string? during, CancellationToken token)
    {
        var project = await Resolve(directory, token);
        var body = new JsonObject { ["title"] = title, ["observation"] = observation, ["location"] = location, ["impact"] = impact, ["suggestedAction"] = action, ["discoveredDuring"] = during, ["directory"] = directory };
        return Wire(await Command(project, "reports", body, token)).ToJsonString();
    }
    public async Task<string> List(string? directory, string? status, int limit, CancellationToken token)
    {
        if (limit is < 1 or > 100) throw new McpException("limit must be 1–100.");
        var projects = directory is not null ? new[] { await Resolve(directory, token) } : (await Projects(token)).Select(row => row!["id"]!.GetValue<string>()).ToArray();
        var items = new List<JsonNode>();
        foreach (var project in projects)
        {
            var result = await Read(PathFor(project, "reports?limit=" + limit + (status is null ? "" : "&status=" + Uri.EscapeDataString(status))), token);
            items.AddRange(result["items"]!.AsArray().Select(row => row!.DeepClone()));
        }
        return Wire(new JsonArray(items.OrderByDescending(row => row["createdAt"]!.GetValue<string>(), StringComparer.Ordinal).Take(limit).ToArray())).ToJsonString();
    }
    private async Task<(string Project, JsonObject Report)> Find(string id, CancellationToken token)
    {
        var matches = new List<(string, JsonObject)>(); var unavailable = false;
        foreach (var project in await Projects(token))
        {
            var key = project!["id"]!.GetValue<string>();
            try { matches.Add((key, (await Read(PathFor(key, "reports/" + Uri.EscapeDataString(id)), token)).AsObject())); }
            catch (ApiFailure error) when (error.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) { unavailable |= error.Status == HttpStatusCode.Forbidden; }
        }
        if (matches.Count == 1) return matches[0];
        throw new McpException(matches.Count > 1 ? "BSR ID is ambiguous across imported projects; inspect the project UI." : unavailable ? "Report not available: at least one project/plugin is disabled. No storage bypass was attempted." : "Report was not found. Import legacy reports through the Boy Scout page if needed.");
    }
    public async Task<string> Get(string id, CancellationToken token) => Wire((await Find(id, token)).Report).ToJsonString();
    public async Task<string> Status(string id, string status, CancellationToken token)
    {
        var (project, report) = await Find(id, token);
        if (report["status"]!.GetValue<string>() == status) return Wire(report).ToJsonString();
        return Wire(await Command(project, "reports/" + Uri.EscapeDataString(id) + "/status", new JsonObject { ["status"] = status, ["expectedUpdatedAt"] = report["updatedAt"]!.DeepClone() }, token)).ToJsonString();
    }
    private async Task<JsonNode> Command(string project, string path, JsonObject body, CancellationToken token)
    {
        // Content-addressed compatibility requests make retries of an identical MCP operation stable.
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(project + "\n" + path + "\n" + body.ToJsonString()));
        var requestId = new Guid(bytes.AsSpan(0, 16));
        try { var existing = await Read(PathFor(project, "receipts/" + requestId), token); return existing["result"]!.DeepClone(); }
        catch (ApiFailure error) when (error.Status == HttpStatusCode.NotFound) { }
        body["requestId"] = requestId.ToString();
        try
        {
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(PathFor(project, path), content, token);
            var text = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode) throw new ApiFailure(response.StatusCode, text);
            var receipt = JsonNode.Parse(text)!;
            if (receipt["requestId"]?.GetValue<string>() != requestId.ToString() || receipt["state"]?.GetValue<string>() != "Completed") throw new McpException("Receipt unconfirmed. Keep requestId " + requestId);
            return receipt["result"]!.DeepClone();
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        { throw new McpException("Write outcome unknown. Do not invent another request. Repeating the identical operation reconciles requestId " + requestId + ". " + error.Message); }
    }
    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static JsonNode Wire(JsonNode value) => value switch
    {
        JsonArray array => new JsonArray(array.Select(item => item is null ? null : Wire(item)).ToArray()),
        JsonObject obj => new JsonObject(obj.Select(pair => new KeyValuePair<string, JsonNode?>(System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(pair.Key), pair.Value is null ? null : Wire(pair.Value)))),
        _ => value.DeepClone()
    };
    private sealed class ApiFailure(HttpStatusCode status, string message) : McpException("Boy Scout API " + (int)status + ": " + message) { internal HttpStatusCode Status => status; }
}
