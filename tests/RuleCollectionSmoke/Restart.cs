using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Host;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.RuleReviews;

static class Restart
{
    public static async Task VerifyAsync(string database, Guid projectId, Guid processId, ProjectStageRuleBindingView expected, ProjectStageRuleVersionView oldVersion)
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(database); builder.Services.AddScoped<RuleCollectionService>();
        builder.Services.AddSingleton<IChatSessions>(new Chats());
        await using var app = builder.Build(); app.MapRuleCollectionEndpoints(); await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) }; var root = $"/api/projects/{projectId}/rule-collections";
        async Task<ProjectStageRuleBindingView> Read() => (await http.GetFromJsonAsync<ProjectStageRuleBindingView>($"{root}/bindings/{processId}", RuleReviewJson.Options))!;
        if (RuleReviewJson.Write(await Read()) != RuleReviewJson.Write(expected)) throw new Exception("HTTP host restart changed immutable decisions/history/current/freshness.");
        using var replay = await http.PostAsJsonAsync($"{root}/{oldVersion.Version.CollectionId}/approve", oldVersion.Approval, RuleReviewJson.Options); replay.EnsureSuccessStatusCode();
        var historical = (await replay.Content.ReadFromJsonAsync<ProjectStageRuleVersionView>(RuleReviewJson.Options))!;
        if (historical.Version.Id != oldVersion.Version.Id || (await Read()).Current!.Version.Id != expected.Current!.Version.Id)
            throw new Exception("Restart replay duplicated an old version or moved the pointer backwards.");
        await app.StopAsync();
        Console.WriteLine("PASS: stopped/restarted isolated HTTP host reloads the same SQLite versions, human decisions and pointer; old idempotent approval remains historical.");
    }
}
