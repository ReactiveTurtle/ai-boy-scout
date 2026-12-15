using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class ObservationAdmissionChecks
{
    internal static async Task RunAsync(string package)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        var root = Path.GetFullPath(Path.Combine("artifacts/standalone-observation-admission", Guid.NewGuid().ToString("N")));
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(package, "plugin.json"), token))!;
        var id = manifest["id"]!.GetValue<string>(); var plugins = Path.Combine(root, "plugins"); var destination = Path.Combine(plugins, id);
        foreach (var file in Directory.GetFiles(package, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(package, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
        }
        Check(manifest["exports"]!.AsArray().Any(item => item?.GetValue<string>() == "application-launch-engine"), "Admission proof requires the standalone owned engine.");
        var project = Guid.NewGuid(); var repository = Path.Combine(root, "repository"); Directory.CreateDirectory(repository);
        await File.WriteAllTextAsync(Path.Combine(destination, PluginInstallation.FileName), JsonSerializer.Serialize(new { projectId = project }), token);
        var identity = new DelayedIdentity(); var settings = new ObservationSettings();
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddGitWorkspaces(); builder.Services.AddSingleton<IGitWorktreeIdentityReader>(identity);
        builder.Services.AddSingleton<IPluginProjectContext>(new ObservationProjects(project, repository)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        var catalog = PluginCatalog.Discover(builder.Services, plugins, logger.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
        string PathFor(int number) => $"/api/plugins/{id}/projects/{project}/launch-observations?directory=" + Uri.EscapeDataString(Path.Combine(root, "worktree-" + number));
        async Task Read(int number)
        {
            using var response = await http.GetAsync(PathFor(number), token);
            Check(response.IsSuccessStatusCode, $"Read {number}: {response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
        }

        // Только модель identity заменена управляемой задержкой. Реальный private host,
        // HTTP, registration/validation limiters и worker исполняются из готового пакета.
        identity.Block(); using var queueCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = new List<Task<HttpResponseMessage>> { http.GetAsync(PathFor(0), queueCancellation.Token) };
        await Until(() => identity.Active == 1, token);
        for (var index = 1; index <= 33; index++) pending.Add(http.GetAsync(PathFor(index), queueCancellation.Token));
        var rejected = await Task.WhenAny(pending).WaitAsync(token); using (var response = await rejected)
            Check(response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadAsStringAsync(token)).Contains("Очередь"), "Registration queue did not refuse its 34th admission.");
        Check(identity.Active == 1 && identity.Maximum == 1, "Registration API validation exceeded one active call.");
        queueCancellation.Cancel();
        foreach (var request in pending) { try { using var response = await request; } catch (OperationCanceledException) { } }
        await Until(() => identity.Active == 0, token); identity.Release();
        for (var index = 0; index < 5; index++) await Read(index);

        identity.Block(); await Until(() => identity.Active == 4, token);
        var waitingRegistration = Read(5);
        await Task.Delay(250, token);
        Check(!waitingRegistration.IsCompleted && identity.Active == 4 && identity.Maximum == 4, "API validation bypassed the four active worker validations.");
        await Read(0); // Готовый snapshot не ждёт ни registration, ни validation.
        identity.Release(); await waitingRegistration;
        for (var index = 6; index < 64; index++) await Read(index);
        using (var overLimit = await http.GetAsync(PathFor(64), token))
            Check(overLimit.StatusCode == HttpStatusCode.Conflict && (await overLimit.Content.ReadAsStringAsync(token)).Contains("64"), "Context limit was not explicit.");
        await Read(0);

        identity.Block(); await Until(() => identity.Active > 0, token);
        var watch = Stopwatch.StartNew(); await app.StopAsync(token); watch.Stop();
        Check(identity.Active == 0 && watch.Elapsed < TimeSpan.FromSeconds(3), "Worker stop failed to cancel active readers.");
        identity.Release();
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            passed = true, standalonePrivateHostHttp = true, registrationActive = 1, registrationQueue = 32,
            sharedApiWorkerValidationMaximum = identity.Maximum, contextLimit = 64, overflowExplicit = true,
            existingSnapshotIndependent = true, cancellationAndSlotReuse = true, shutdownMilliseconds = watch.Elapsed.TotalMilliseconds,
            identityIsControlledFixture = true, nativeWorktreeValidationProven = false, realServiceManagementStarted = false,
            productionPackagesInstalled = false,
        }), token);
        Console.WriteLine("PASS standalone API/worker bounded admission, context limit, cancellation/reuse and shutdown: " + root);
    }
    private static async Task Until(Func<bool> condition, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
    private static void Check(bool value, string error) { if (!value) throw new Exception(error); }
    private sealed class DelayedIdentity : IGitWorktreeIdentityReader
    {
        private TaskCompletionSource? gate;
        private int active, maximum, total;
        internal int Active => Volatile.Read(ref active);
        internal int Maximum => Volatile.Read(ref maximum);
        internal int Total => Volatile.Read(ref total);
        internal void Block() => Volatile.Write(ref gate, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        internal void Release() => Interlocked.Exchange(ref gate, null)?.TrySetResult();
        public async Task<GitWorktreeIdentity> ReadAsync(string repository, string directory, CancellationToken token)
        {
            var count = Interlocked.Increment(ref active); Interlocked.Increment(ref total);
            int previous; do { previous = Maximum; if (count <= previous) break; } while (Interlocked.CompareExchange(ref maximum, count, previous) != previous);
            try
            {
                if (Volatile.Read(ref gate) is { } pending) await pending.Task.WaitAsync(token);
                return new("Ready", null, directory, "fixture", DateTimeOffset.UtcNow);
            }
            finally { Interlocked.Decrement(ref active); }
        }
    }
}
