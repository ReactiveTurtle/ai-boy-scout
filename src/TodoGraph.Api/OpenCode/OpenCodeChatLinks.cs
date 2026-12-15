using TodoGraph.Application.Processes;

namespace TodoGraph.Api.OpenCode;

/// <summary>Project persisted v1 links without rewriting task history. Resolve the current service on click.</summary>
public static class OpenCodeChatLinks
{
    public static string ForSession(string sessionId) => "/api/opencode/chat/" + Uri.EscapeDataString(sessionId);

    public static string? FromStored(string? url)
    {
        if (url is null) return null;
        var path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;
        var id = path.Split('/').LastOrDefault();
        return id is not null && id.StartsWith("ses", StringComparison.Ordinal) ? ForSession(Uri.UnescapeDataString(id)) : url;
    }

    public static ProcessRunDto Project(ProcessRunDto run) => run with
    {
        StageExecutions = run.StageExecutions.Select(stage => stage with { ChatUrl = FromStored(stage.ChatUrl) }).ToArray(),
        Refresh = run.Refresh is { SessionId: { } sessionId } refresh
            ? refresh with { ChatUrl = ForSession(sessionId) } : run.Refresh,
    };
}
