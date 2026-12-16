using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Plugins.Host;

internal static class HostImportScenario
{
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static async Task RunMembershipAsync(string binaries)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var root = Path.GetFullPath(Path.Combine(binaries, "membership-" + Guid.NewGuid().ToString("N")));
        var packages = Path.Combine(root, "plugins"); var data = Path.Combine(root, "data"); Directory.CreateDirectory(data);
        var package = Path.Combine(packages, "isolated-proof"); Copy(Path.Combine(binaries, "v1"), package); Manifest(package, "isolated-proof", "1.0.0", []);
        File.WriteAllText(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = Project }));
        var settings = new Settings(); var membership = new Membership(data);
        WebApplication Build(bool imports)
        {
            var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
            builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, data)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            if (imports) builder.Services.AddSingleton<IGitWorktreeMembershipReader>(membership);
            using var logs = LoggerFactory.Create(options => options.ClearProviders()); var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
            var app = builder.Build(); catalog.Map(app); return app;
        }
        var path = $"/api/plugins/isolated-proof/projects/{Project}/membership";
        await using (var app = Build(false))
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            using var response = await http.GetAsync(path, token);
            Check(response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadAsStringAsync(token)).Contains("Host capability IGitWorktreeMembershipReader"),
                "Missing membership capability did not fail closed with host recovery guidance");
            await app.StopAsync(token);
        }
        var retained = new List<Task<string>>();
        await using (var app = Build(true))
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var expected = "1.0.0";
            for (var round = 1; round <= 6; round++)
            {
                var read = http.GetStringAsync(path, token); retained.Add(read);
                Check(await read == "Ready|" + data && membership.Reads == round, "Private import did not forward to the root SDK service");
                var version = "1." + round + ".0";
                var result = await runtime.ReloadAsync("isolated-proof", expected, _ => { Copy(Path.Combine(binaries, "v2"), package); Manifest(package, "isolated-proof", version, []); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
                Check(result.RetiredGenerations == round, "Membership bridge retained a private generation"); expected = version;
            }
            using (var foreign = await http.GetAsync($"/api/plugins/isolated-proof/projects/{Guid.NewGuid()}/membership", token))
                Check(foreign.StatusCode == HttpStatusCode.Forbidden && membership.Reads == 6, "Foreign project reached the shared SDK through the private API");
            await settings.SetEnabledAsync(Project, "isolated-proof", false, token);
            using (var disabled = await http.GetAsync(path, token))
                Check(disabled.StatusCode == HttpStatusCode.Forbidden && membership.Reads == 6, "Disabled private API still called the SDK");
            await app.StopAsync(token); GC.KeepAlive(retained);
        }
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, actualPrivateHttpImport = true, retiredGenerations = 6, missingCapabilityFailClosed = true,
            projectAndDisabledGuards = true, sdkIsControlledFixture = true, nativeGitProvenSeparately = true, installed = false,
        }), token);
        Console.WriteLine("PASS membership SDK private HTTP import, missing capability, ownership/disabled and six collected generations: " + root);
    }

    private sealed class Membership(string root) : IGitWorktreeMembershipReader
    {
        internal int Reads;
        public Task<GitWorktreeMembershipSnapshot> ReadAsync(string repositoryPath, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Check(repositoryPath == root, "Project context was not forwarded"); Interlocked.Increment(ref Reads);
            return Task.FromResult(new GitWorktreeMembershipSnapshot(root, "Ready", null, DateTimeOffset.UtcNow, [new(root, "Ready", null)]));
        }
    }

    internal static async Task RunAsync(string binaries)
    {
        var root = Path.GetFullPath(Path.Combine(binaries, "imports-" + Guid.NewGuid().ToString("N"))); var packages = Path.Combine(root, "plugins"); var data = Path.Combine(root, "data");
        Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "intent.txt"), "durable");
        var package = Path.Combine(packages, "isolated-proof"); Copy(Path.Combine(binaries, "v1"), package); Manifest(package, "isolated-proof", "1.0.0", []);
        var marker = Path.Combine(packages, "development-chat"); Copy(Path.Combine(binaries, "marker"), marker); Manifest(marker, "development-chat", "1.0.0", [IsolatedExports.DevelopmentChatFeature]);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var settings = new Settings(); var counts = new Counts();
        WebApplication Build(bool imports)
        {
            var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
            builder.Configuration["OwnedImportFixture"] = "root-config-snapshot";
            builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, data)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            if (imports) { builder.Services.AddScoped<IChatSessions>(_ => new Chats(counts)); builder.Services.AddScoped<IReadOnlyChatRuns, Runs>(); }
            using var logs = LoggerFactory.Create(options => options.ClearProviders()); var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
            var app = builder.Build(); catalog.Map(app); return app;
        }
        await using (var app = Build(false))
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var response = await http.GetAsync($"/api/plugins/isolated-proof/projects/{Project}/imports", token);
            Check(response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadAsStringAsync(token)).Contains("Host capability IChatSessions"), "Missing import did not fail closed with applicable host recovery path");
            await app.StopAsync(token);
        }
        await using (var app = Build(true))
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var retained = new List<Task>();
            Check(app.Services.GetRequiredService<IDevelopmentChatFeature>().GetType().Assembly == typeof(PluginCatalog).Assembly, "Private marker instance escaped root");
            await using var rootScope = app.Services.CreateAsyncScope(); var availability = rootScope.ServiceProvider.GetRequiredService<IPluginProjectAvailability>();
            Check(await availability.EnabledAsync("development-chat", Project, token), "Loaded marker unavailable");
            await settings.SetEnabledAsync(Project, "development-chat", false, token); Check(!await availability.EnabledAsync("development-chat", Project, token), "Disabled marker still available");
            await settings.SetEnabledAsync(Project, "development-chat", true, token);
            var expected = "1.0.0";
            for (var round = 1; round <= 6; round++)
            {
                var read = http.GetStringAsync($"/api/plugins/isolated-proof/projects/{Project}/imports", token); retained.Add(read);
                Check(await read == "scoped-session|root-config-snapshot", "Session/config import did not reach existing owner service");
                var callback = http.GetStringAsync($"/api/plugins/isolated-proof/projects/{Project}/import-callback", token); retained.Add(callback);
                Check(await callback == "callback-completed" && File.Exists(Path.Combine(data, "import-callback")), "Awaited SessionManagement consumer callback not invoked");
                var version = "1." + round + ".0";
                var result = await runtime.ReloadAsync("isolated-proof", expected, _ => { Copy(Path.Combine(binaries, "v2"), package); Manifest(package, "isolated-proof", version, []); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
                Check(result.RetiredGenerations == round, "Import proxy or completed callback retained private ALC"); expected = version;
            }
            Check(counts.Created == 6 && counts.Disposed == 6 && counts.DoubleDisposed == 0, "Root scoped services were disposed twice or leaked");
            await app.StopAsync(token); GC.KeepAlive(retained);
        }
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, retiredGenerations = 6, scopedSessionImport = true,
            callbackLifetime = true, configurationSnapshot = true, missingCapabilityFailClosed = true, markerEnablement = true, rootDisposalOnce = true, installed = false }), token);
        Console.WriteLine("PASS isolated explicit imports/marker: owner service/callback/config, missing-capability refusal, no double disposal and 6 collected generations. " + root);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Copy(string source, string target) { Directory.CreateDirectory(target); foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true); }
    private static void Manifest(string directory, string id, string version, string[] exports) => File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new
    { id, name = "Owned imports fixture", version, apiVersion = 1, assembly = "RuntimeFixture.dll", contributions = Array.Empty<object>(), runtimeMode = "isolated-v1", exports }));
    private sealed class Counts { public int Created, Disposed, DoubleDisposed; }
    private sealed class Chats : IChatSessions, IDisposable
    {
        private readonly Counts counts; private bool disposed;
        internal Chats(Counts counts) { this.counts = counts; counts.Created++; }
        public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Task.FromResult<ChatInfo?>(new(id, "scoped-session", "."));
        public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) => throw new NotSupportedException("Read-only fixture");
        public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException("Read-only fixture");
        public void Dispose() { if (disposed) counts.DoubleDisposed++; else { disposed = true; counts.Disposed++; } }
    }
    private sealed class Runs : IReadOnlyChatRuns
    {
        public async Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token)
        { await guard(); await beforeSubmit(); return "callback-completed"; }
    }
}
