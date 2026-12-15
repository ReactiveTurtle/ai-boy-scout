using System.ComponentModel;
using ModelContextProtocol.Server;

namespace BoyScout.Mcp.Tools;

[McpServerToolType]
public sealed class BoyScoutReportTools
{
    [McpServerTool(Name = "boy_scout_add", Title = "Add Boy Scout report", Destructive = false, OpenWorld = false)]
    [Description("Record a verified issue outside the current task through the TodoGraph Boy Scout plugin. This does not authorize fixing it. Identical request content is reconciled, not blindly duplicated.")]
    public static Task<string> Add(ScoutApiClient api, McpProjectContext context,
        [Description("Short actionable title")] string title,
        [Description("Verified current behavior or condition")] string observation,
        [Description("Absolute project/worktree path; mandatory in shared mode")] string? project = null,
        [Description("File, symbol, or component")] string? location = null,
        [Description("Practical consequence")] string? impact = null,
        [Description("Possible next step, not an instruction to edit")] string? suggested_action = null,
        [Description("Task/iteration/session reference")] string? discovered_during = null,
        CancellationToken cancellationToken = default) => api.Add(context.ResolveForAdd(project), title, observation, location, impact, suggested_action, discovered_during, cancellationToken);

    [McpServerTool(Name = "boy_scout_list", Title = "List Boy Scout reports", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("List recent reports through the plugin, optionally filtered by project/status. An unavailable source is an explicit error, never a successful empty list.")]
    public static Task<string> List(ScoutApiClient api, McpProjectContext context, string? project = null, ReportStatusArgument? status = null, int limit = 50,
        CancellationToken cancellationToken = default) => api.List(project is null ? null : context.Resolve(project), status?.ToString().ToLowerInvariant(), limit, cancellationToken);

    [McpServerTool(Name = "boy_scout_get", Title = "Get Boy Scout report", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Get one full report by stable BSR ID, including original observation and history. No direct storage fallback.")]
    public static Task<string> Get(ScoutApiClient api, string id, CancellationToken cancellationToken = default) => api.Get(id, cancellationToken);

    [McpServerTool(Name = "boy_scout_update_status", Title = "Update Boy Scout report status", OpenWorld = false)]
    [Description("Change report status through its owner's guarded API, preserving the original observation. Only a human moves it to accepted/planned/dismissed; resolved requires verified evidence.")]
    public static Task<string> UpdateStatus(ScoutApiClient api, string id, ReportStatusArgument status, CancellationToken cancellationToken = default) => api.Status(id, status.ToString().ToLowerInvariant(), cancellationToken);
}
