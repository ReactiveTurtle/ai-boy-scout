using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

internal sealed class UnifiedRemarksFixture : IAsyncDisposable
{
    private readonly WebApplication app;
    public string Server => app.Urls.Single();
    public string MrUrl => Server + "/group/project/-/merge_requests/7";
    public DateTimeOffset NewDate { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset MiddleDate { get; set; } = DateTimeOffset.UtcNow.AddMinutes(-1);
    public string Head { get; set; } = new('a', 40);
    public int ExternalWrites { get; private set; }
    private UnifiedRemarksFixture(WebApplication app) { this.app = app; }
    public static async Task<UnifiedRemarksFixture> StartAsync(CancellationToken token)
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var fixture = new UnifiedRemarksFixture(builder.Build());
        fixture.app.MapGet("/{**path}", (HttpContext context) => fixture.Read(context));
        fixture.app.MapMethods("/{**path}", ["POST", "PUT", "DELETE"], () => { fixture.ExternalWrites++; return Results.StatusCode(403); });
        await fixture.app.StartAsync(token); return fixture;
    }
    private IResult Read(HttpContext context)
    {
        var path = context.Request.Path.Value!;
        if (path.EndsWith("/user", StringComparison.Ordinal)) return Results.Json(new { id = 99, username = "fixture-user" });
        if (path.EndsWith("/discussions", StringComparison.Ordinal)) return Results.Json(new[] {
            Discussion("remote-new", 101, "GitLab: полный **комментарий**\n\nЭто отдельное обсуждение, закрытое в GitLab, но не у нас.", NewDate, true),
            Discussion("remote-middle", 102, "GitLab: проверить отдельное закрытие у нас", MiddleDate, false),
            Discussion("remote-local-closed", 103, "GitLab: уже закрыто у нас", MiddleDate.AddSeconds(-1), false)
        });
        if (path.EndsWith("/merge_requests/7", StringComparison.Ordinal)) return Results.Json(new { project_id = 42, source_project_id = 42, iid = 7,
            web_url = MrUrl, title = "Unified remarks fixture", state = "opened", source_branch = "feature/review", target_branch = "main", sha = Head });
        // No remote is configured in this Git fixture: discovery never selects a foreign MR.
        if (path.EndsWith("/merge_requests", StringComparison.Ordinal)) return Results.Json(Array.Empty<object>());
        return Results.NotFound();
    }
    private static object Discussion(string id, long noteId, string body, DateTimeOffset at, bool resolved) => new { id, notes = new[] {
        new { id = noteId, system = false, body, author = new { id = 15, username = "fixture-reviewer" }, created_at = at, updated_at = at,
            resolvable = true, resolved }
    } };
    public async ValueTask DisposeAsync() { await app.StopAsync(); await app.DisposeAsync(); }
}
