using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TodoGraph.Application.Processes;

static class RulePlans
{
    public static string Route(Guid projectId, Guid taskId, Guid runId, Guid executionId) => $"/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-plan";
    public static async Task<JsonElement> ReadAsync(HttpClient http, Guid projectId, Guid taskId, ProcessRunDto run)
    {
        using var response = await http.GetAsync(Route(projectId, taskId, run.Id, run.CurrentStageExecutionId!.Value)); response.EnsureSuccessStatusCode();
        if (response.Headers.CacheControl?.NoStore != true) throw new Exception("Rule plan response is cacheable.");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    public static async Task<string> VerifyFirstAsync(HttpClient http, Guid projectId, Guid taskId, ProcessRunDto run)
    {
        var plan = await ReadAsync(http, projectId, taskId, run); var requirements = plan.GetProperty("requirements").EnumerateArray().ToArray();
        if (!requirements.Select(item => item.GetProperty("key").GetString()).SequenceEqual(["stage:OWN", "project:OWN"]) ||
            plan.GetProperty("projectSelection").GetString() != "Published" ||
            plan.GetProperty("projectVersion").GetProperty("id").GetGuid() != run.ProjectStageRules!.Version!.Id ||
            requirements[0].GetProperty("verificationKind").ValueKind != JsonValueKind.Null ||
            requirements[1].GetProperty("verificationKind").GetString() != "Execution" || requirements[1].GetProperty("citations").GetArrayLength() == 0)
            throw new Exception("HTTP plan lost namespace collision/kind/citations/pinned provenance.");
        var executionId = run.CurrentStageExecutionId!.Value;
        foreach (var path in new[] { Route(Guid.NewGuid(), taskId, run.Id, executionId), Route(projectId, Guid.NewGuid(), run.Id, executionId),
            Route(projectId, taskId, Guid.NewGuid(), executionId), Route(projectId, taskId, run.Id, Guid.NewGuid()) })
        {
            using var response = await http.GetAsync(path); if (response.StatusCode != HttpStatusCode.NotFound) throw new Exception("Foreign project/task/run/execution revealed a plan.");
        }
        return plan.GetProperty("hash").GetString()!;
    }
}
