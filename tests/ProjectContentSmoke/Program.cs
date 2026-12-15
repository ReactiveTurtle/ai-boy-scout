using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts/project-content", Guid.NewGuid().ToString("N")));
var packages = Path.Combine(output, "plugins"); Directory.CreateDirectory(packages);
var first = Guid.Parse("11111111-1111-1111-1111-111111111111");
var second = Guid.Parse("22222222-2222-2222-2222-222222222222");
var empty = Guid.Parse("33333333-3333-3333-3333-333333333333");
var settings = new Settings([first, second, empty]);
await Package("screen-proof", first); await Package("foreign-screen", second);
var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
builder.Services.AddSingleton<IPluginProjectSettings>(settings);
builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects([first, second, empty], output));
using var logs = LoggerFactory.Create(options => options.ClearProviders());
var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
await using var app = builder.Build(); catalog.Map(app);
app.MapGet("/api/projects", () => new[] { first, second, empty }.Select(id => new { id, name = "Изолированный проект " + id, fullPath = output }));
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<object>(), nextNotificationsBefore = (long?)null });
app.MapGet("/api/workshop/attention", () => new { items = Array.Empty<object>(), errors = Array.Empty<string>() });
app.Map("/api/{**unknown}", () => Results.NotFound());
var webroot = Path.GetFullPath("src/TodoGraph.Api/wwwroot");
Check(File.Exists(Path.Combine(webroot, "index.html")), "Build the current host UI in the same verification chain before this fixture (tests/ProjectContentSmoke/run.ps1). No stale assets fallback is supported.");
using var files = new PhysicalFileProvider(webroot);
app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = files });
await app.StartAsync(token);
try
{
    using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
    var document = await http.GetStringAsync($"/projects/{first}/content", token);
    var entry = Regex.Match(document, "<script[^>]*src=\"([^\"]+)\"").Groups[1].Value;
    Check(entry.Length > 0, "Built host UI has no script entry.");
    using (var scriptResponse = await http.GetAsync("/" + entry.TrimStart('/'), token))
        Check(scriptResponse.Content.Headers.ContentType?.MediaType is "text/javascript" or "application/javascript", "Static host JS was shadowed by the fixture's document fallback: " + scriptResponse.Content.Headers.ContentType);
    var discovery = await http.GetFromJsonAsync<JsonObject>($"/api/plugin-catalog?projectId={first}", token) ?? throw new Exception("Missing catalogue");
    var slot = discovery["slots"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == "project.content")!;
    Check(slot["context"]!.GetValue<string>() == "project" && slot["contextFields"]!.AsArray().All(item => item!.GetValue<string>() != "directory"), "Project content incorrectly requires worktree scope.");
    Check(discovery["plugins"]!.AsArray().Any(item => item!["id"]!.GetValue<string>() == "screen-proof") &&
        discovery["plugins"]!.AsArray().All(item => item!["id"]!.GetValue<string>() != "foreign-screen"), "Actual discovery leaked a foreign owner.");
    using (var foreign = await http.PostAsJsonAsync($"/api/plugins/projects/{second}/screen-proof/enabled", new { enabled = true }, token))
        Check(foreign.StatusCode == HttpStatusCode.Forbidden, "Foreign project claimed the screen owner.");
    await File.WriteAllTextAsync(Path.Combine(output, "fixture.json"), JsonSerializer.Serialize(new { url = app.Urls.Single(), first, second, empty }), token);
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ProjectContentSmoke/browser.mjs", app.Urls.Single(), first.ToString(), second.ToString(), empty.ToString(), output }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start) ?? throw new Exception("Cannot start browser fixture.");
        try { await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome project-content scenario failed."); }
        finally
        {
            if (!browser.HasExited) { browser.Kill(entireProcessTree: true); await browser.WaitForExitAsync(CancellationToken.None); }
        }
    }
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualHostCatalog = true, actualHostGuards = true, browser = args.Contains("--browser"), installed = false }), token);
    Console.WriteLine("PASS project.content actual host HTTP/ownership and " + (args.Contains("--browser") ? "visible Chrome. " : "no browser requested. ") + output);
}
finally { await app.StopAsync(token); }

async Task Package(string id, Guid owner)
{
    var directory = Path.Combine(packages, id); Directory.CreateDirectory(directory);
    await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new { id, name = "Synthetic screen fixture", version = "1.0.0", apiVersion = 1,
        contributions = new[] { new { slot = "project.content", entry = "main.js", element = "tg-" + id, order = 10 } } }), token);
    await File.WriteAllTextAsync(Path.Combine(directory, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = owner }), token);
    var script = """
        customElements.define('tg-ID', class extends HTMLElement {
          set context(value) { this.scope = structuredClone(value); this.render(); }
          get context() { return this.scope; }
          connectedCallback() {
            this.innerHTML = '<section class="screen-fixture"><h1>Проверка плагинного экрана проекта</h1><p data-scope></p><nav aria-label="Разделы тестового плагина"><button type="button">Worktree</button><button type="button">Плагины</button></nav><label>Черновик тестового плагина<input aria-label="Черновик тестового плагина"></label><p data-section>Worktree — тестовая область</p></section>';
            this.querySelectorAll('button').forEach(button => button.onclick = () => this.querySelector('[data-section]').textContent = button.textContent + ' — тестовая область');
            this.render();
          }
          disconnectedCallback() { window.disconnectedScreens = (window.disconnectedScreens || 0) + 1; }
          render() { if (this.querySelector('[data-scope]')) this.querySelector('[data-scope]').textContent = this.scope?.projectId || ''; }
        });
        """.Replace("ID", id);
    await File.WriteAllTextAsync(Path.Combine(directory, "main.js"), script, token);
}
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
sealed class Projects(Guid[] known, string root) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => known.Contains(projectId) ? Task.FromResult(root) : throw new KeyNotFoundException();
    public Task DemandIdleAsync(Guid projectId, string path, CancellationToken token) => Task.CompletedTask;
}
sealed class Settings(Guid[] known) : IPluginProjectSettings
{
    private readonly ConcurrentDictionary<(Guid, string), bool> disabled = new();
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token)
    {
        if (!known.Contains(projectId)) throw new KeyNotFoundException();
        return Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Item1 == projectId && item.Value).Select(item => item.Key.Item2).ToHashSet(StringComparer.Ordinal));
    }
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token)
    { if (!known.Contains(projectId)) throw new KeyNotFoundException(); disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
}
