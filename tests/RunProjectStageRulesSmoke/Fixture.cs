using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModuleContracts.Sessions;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Host;
using TodoGraph.Infrastructure;

sealed class Fixture(WebApplication app, HttpClient http, HttpClient native, CaptureGate gate) : IAsyncDisposable
{
    public IServiceProvider Services => app.Services;
    public HttpClient Http => http;
    public CaptureGate Gate => gate;
    public static async Task<Fixture> StartAsync(string database, Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(database);
        var gate = new CaptureGate(); builder.Services.AddDbContext<TodoGraph.Infrastructure.Persistence.TodoGraphDbContext>(options => options.AddInterceptors(gate));
        builder.Services.AddScoped<RuleCollectionService>().AddSingleton<IChatSessions, UnusedChats>();
        builder.Services.AddScoped<StageRuleCheckService>();
        builder.Services.AddScoped<StageRuleCheckMaterials>().AddScoped<StageRuleCheckAttempts>();
        builder.Services.AddScoped<StageRuleDispatch>();
        builder.Services.AddScoped<StageRuleReportValidations>();
        builder.Services.AddScoped<StageRuleDecisionService>();
        builder.Services.AddScoped<StageRuleAssessmentService>();
        builder.Services.AddScoped<StageRuleFixClaimService>();
        builder.Services.AddScoped<StageRuleFindingRecheckMaterials>();
        builder.Services.AddScoped<StageRuleFindingRecheckJobs>();
        builder.Services.AddScoped<StageRuleFindingRecheckDispatch>();
        builder.Services.AddSingleton<ProcessRunCancellation>().AddSingleton<OpenCodeInboxState>().AddScoped<ProcessRunStopper>();
        var native = new HttpClient(new StopTransport());
        builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(native, Options.Create(new OpenCodeServerOptions())));
        configure?.Invoke(builder.Services);
        var app = builder.Build(); app.MapRuleCollectionEndpoints(); app.MapProcessEndpoints(); app.MapProcessRunEndpoints(); app.MapStageRuleCheckEndpoints();
        await app.StartAsync(); return new(app, new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) }, native, gate);
    }
    public async ValueTask DisposeAsync() { http.Dispose(); native.Dispose(); await app.StopAsync(); await app.DisposeAsync(); }
    private sealed class UnusedChats : IChatSessions
    {
        public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) => throw new Exception("No live collector/model in capture test.");
        public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Task.FromResult<ChatInfo?>(null);
        public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => Task.FromResult<ChatMessages?>(null);
    }
    private sealed class StopTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/session", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<object>()) });
            if (request.Method == HttpMethod.Post && path.EndsWith("/abort", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(true) });
            throw new Exception("Unexpected native operation: " + request.Method + " " + path);
        }
    }
}
