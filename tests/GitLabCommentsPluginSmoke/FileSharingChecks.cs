using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;
using GitWorkspaces;

internal static class FileSharingChecks
{
    public static async Task RunAsync(string output, string packages, string directory, Guid projectId, string server, string mrUrl,
        GitLabFixture gitlab, string[] args, CancellationToken token)
    {
        var expectedFailure = args.Contains("--expect-sharing-failure");
        var data = Path.Combine(output, "sharing-data"); gitlab.LargeNote = true;
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Configuration["GitLabComments:ServerUrl"] = server; builder.Configuration["GitLabComments:Token"] = GitLabFixture.Secret;
        builder.Configuration["GitLabComments:DataDirectory"] = data;
        builder.Services.AddSingleton<IPluginProjectContext>(new Projects(projectId, directory)); builder.Services.AddSingleton<IPluginProjectSettings>(new ProjectSettings(projectId));
        builder.Services.AddGitWorkspaces();
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        builder.Services.RemoveAll<IHostedService>();
        using var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
        await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
        using var client = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
        var path = $"/api/plugins/gitlab-comments/projects/{projectId}/subscriptions";
        using var subscribed = await client.PostAsJsonAsync(path, await WorktreeFixture.SubscribeBody(client, projectId, directory, mrUrl, token), token); subscribed.EnsureSuccessStatusCode();
        var subscription = await subscribed.Content.ReadFromJsonAsync<JsonElement>(token); var id = subscription.GetProperty("id").GetGuid();
        var discussion = subscription.GetProperty("snapshot").GetProperty("discussions").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "d-1");
        var version = discussion.GetProperty("version").GetString(); var file = Path.Combine(data, id.ToString("N") + ".json");
        var failures = new ConcurrentQueue<object>(); var readerCount = 0; var writerCount = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var response = await client.GetAsync(path, stop.Token);
                    var text = await response.Content.ReadAsStringAsync(stop.Token);
                    Interlocked.Increment(ref readerCount);
                    if (!response.IsSuccessStatusCode) { failures.Enqueue(new { operation = "read", status = (int)response.StatusCode, text }); if (expectedFailure) break; }
                    else using (var parsed = JsonDocument.Parse(text))
                        if (parsed.RootElement.GetArrayLength() != 1 || parsed.RootElement[0].GetProperty("snapshot").GetProperty("discussions").GetArrayLength() != 101)
                            throw new Exception("Torn/incomplete snapshot during concurrent reads");
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }, token)).ToArray();
        try
        {
            for (var index = 0; index < 120; index++)
            {
                using var response = await client.PutAsJsonAsync(path + $"/{id}/mark", new { discussionId = "d-1", expectedVersion = version, state = index % 2 == 0 ? "Selected" : "Done" }, token);
                Interlocked.Increment(ref writerCount);
                if (!response.IsSuccessStatusCode) failures.Enqueue(new { operation = "write", status = (int)response.StatusCode, text = await response.Content.ReadAsStringAsync(token) });
                if (expectedFailure && !failures.IsEmpty) break;
            }
        }
        finally { stop.Cancel(); await Task.WhenAll(readers); }
        var captured = failures.ToArray();
        await File.WriteAllTextAsync(Path.Combine(output, expectedFailure ? "sharing-before.json" : "sharing-after.json"), JsonSerializer.Serialize(new
        { expectedFailure, readerCount, writerCount, failures = captured, actualPublishedDllAndHttp = true }), token);
        if (expectedFailure)
        {
            if (captured.Length == 0) throw new Exception("Concurrent production store did not reproduce the expected sharing failure; no fix proof yet.");
            Console.WriteLine("REPRODUCED concurrent production GitLab state reader/writer HTTP failure before patch. " + output);
        }
        else
        {
            if (captured.Length != 0) throw new Exception("Concurrent state reader/writer failed; see sharing-after.json: " + output);
            // Hold the actual synchronous production read coordinator. The writer
            // must wait, not fail or replace an open Windows generation.
            var storeType = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("TodoGraph.GitLabCommentsPlugin.ReviewStore")).Single(type => type is not null)!;
            var coordinate = storeType.GetMethod("WithSnapshotLock", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            using var held = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); string? observed = null;
            var oldReader = Task.Run(() => coordinate.Invoke(null, [file, (Action)(() =>
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var old = JsonDocument.Parse(stream); observed = old.RootElement.GetProperty("marks").GetProperty("d-1").GetProperty("state").GetString();
                held.Set(); if (!release.Wait(TimeSpan.FromSeconds(15), token)) throw new Exception("Test reader release timed out");
            })]), token);
            if (!held.Wait(TimeSpan.FromSeconds(15), token)) throw new Exception("Test reader not held");
            try
            {
                var update = client.PutAsJsonAsync(path + $"/{id}/mark", new { discussionId = "d-1", expectedVersion = version, state = "Selected" }, token);
                await Task.Delay(100, token);
                if (update.IsCompleted) throw new Exception("Writer did not wait for the coordinated reader");
                release.Set(); await oldReader;
                using var result = await update; result.EnsureSuccessStatusCode();
            }
            finally { release.Set(); await oldReader; }
            if (observed != "Done") throw new Exception("Coordinated reader did not retain complete old state");
            var fresh = await client.GetFromJsonAsync<JsonElement>(path, token);
            if (fresh[0].GetProperty("marks").GetProperty("d-1").GetProperty("state").GetString() != "Selected") throw new Exception("New reader did not see new generation");
            // A different .NET process uses the same production mutex identity.
            coordinate.Invoke(null, [file, (Action)(() => Child("--sharing-lock-child"))]);
            var name = (string)storeType.GetMethod("SnapshotMutexName", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [file])!;
            using (var liveHandle = new Mutex(false, name))
            {
                Child("--sharing-lock-abandon"); // Abrupt child exit while owning this kernel object.
                var recovered = false;
                coordinate.Invoke(null, [file, (Action)(() => { using var json = JsonDocument.Parse(File.ReadAllText(file)); recovered = json.RootElement.GetProperty("id").GetGuid() == id; })]);
                if (!recovered) throw new Exception("Abandoned mutex did not permit validated recovery");
            }
            await File.WriteAllTextAsync(Path.Combine(output, "sharing-pinned-reader.json"), JsonSerializer.Serialize(new { passed = true, writerWaitedForProductionReadCoordinator = true,
                oldGeneration = "Done", newGeneration = "Selected", interprocessMutexVerified = true, abandonedOwnerRecovered = true }), token);
            Console.WriteLine("PASS concurrent production GitLab state read/replace and coordinated old/new generations. " + output);
            void Child(string mode)
            {
                var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { typeof(FileSharingChecks).Assembly.Location, mode, file }) start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                if (!process.WaitForExit(15000)) throw new Exception("Isolated lock child timed out");
                if (process.ExitCode != 0) throw new Exception("Isolated lock child failed: " + process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd());
            }
        }
        await app.StopAsync(token);
    }
    public static void ChildLock(string packages, string file, bool abandon)
    {
        if (!Path.GetFullPath(file).StartsWith(Path.GetFullPath("artifacts/gitlab-comments") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Lock child is isolated-fixture only");
        using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
        using var catalog = PluginCatalog.Discover(new ServiceCollection(), packages, logs.CreateLogger("Plugins"));
        var storeType = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("TodoGraph.GitLabCommentsPlugin.ReviewStore")).Single(type => type is not null)!;
        var name = (string)storeType.GetMethod("SnapshotMutexName", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [file])!;
        var mutex = new Mutex(false, name);
        if (abandon)
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(3))) throw new Exception("Child could not acquire owner mutex");
            Environment.Exit(0); // Intentional isolated crash, without ReleaseMutex/Dispose.
        }
        if (mutex.WaitOne(TimeSpan.FromMilliseconds(500))) { mutex.ReleaseMutex(); throw new Exception("Child acquired a mutex still held by the parent process"); }
        mutex.Dispose();
    }
}
