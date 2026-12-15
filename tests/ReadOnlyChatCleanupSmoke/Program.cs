using System.Diagnostics;
using ModuleContracts.Sessions;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1.");
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "readonly-chat-cleanup", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
var results = new List<string>();

async Task Case(string name, Func<Fixture, Task> run)
{
    await using var fixture = await Fixture.CreateAsync(Path.Combine(output, name), token);
    await run(fixture);
    Check(fixture.Creates == 1 && fixture.Connects <= 1, name + ": replacement session/connection");
    Check(fixture.Prompts <= 1, name + ": repeated prompt");
    Check(fixture.Interrupts <= 1, name + ": repeated interruption");
    results.Add(name);
    Console.WriteLine("PASS " + name);
}
Task Noop() => Task.CompletedTask;
async Task<Exception> Failure(Task<string> task)
{
    try { await task.WaitAsync(token); }
    catch (Exception error) { return error; }
    throw new Exception("Expected run failure.");
}

await Case("default-false", async f =>
{
    f.FailPrompt = true;
    Check(!f.Request.InterruptOnFailure, "Opt-in became default");
    Check(await Failure(f.Run(f.Request, Noop, Noop, token)) is HttpRequestException, "Original POST error lost");
    Check(f.Prompts == 1 && f.Interrupts == 0, "Default consumer was interrupted");
});
await Case("uncertain-post-awaited", async f =>
{
    f.FailPrompt = true; f.HoldInterrupt = true;
    var before = 0;
    var run = f.Run(f.Request with { InterruptOnFailure = true }, () => { before++; return Task.CompletedTask; }, Noop, token);
    await f.InterruptEntered.Task.WaitAsync(token);
    Check(!run.IsCompleted && before == 1 && f.Prompts == 1, "Run completed before native interrupt response");
    f.ReleaseInterrupt.TrySetResult();
    Check(await Failure(run) is HttpRequestException && f.Interrupts == 1, "Uncertain admission not interrupted once");
    Check(f.LastPrompt?["id"]?.GetValue<string>() == f.Request.InputId && f.LastPrompt?["text"]?.GetValue<string>() == f.Request.Context &&
        f.LastPrompt?["delivery"]?.GetValue<string>() == "queue" && f.LastPrompt?["resume"]?.GetValue<bool>() == true,
        "Historical input/context or sole POST semantics changed");
});
await Case("before-submit-failed", async f =>
{
    var original = new InvalidOperationException("durable intent failed");
    var error = await Failure(f.Run(f.Request with { InterruptOnFailure = true }, () => Task.FromException(original), Noop, token));
    Check(ReferenceEquals(error, original) && f.Prompts == 0 && f.Interrupts == 0, "Failed beforeSubmit authorized cleanup");
});
await Case("caller-cancel-sent-post", async f =>
{
    f.HoldPrompt = true; f.HoldInterrupt = true;
    using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
    var run = f.Run(f.Request with { InterruptOnFailure = true }, Noop, Noop, caller.Token);
    await f.PromptEntered.Task.WaitAsync(token); caller.Cancel();
    await f.InterruptEntered.Task.WaitAsync(token);
    Check(!run.IsCompleted, "Cancellation returned before native interrupt response");
    f.ReleaseInterrupt.TrySetResult();
    Check(await Failure(run) is OperationCanceledException && f.Interrupts == 1, "Caller cancellation lost independent cleanup");
});
await Case("caller-cancel-read-queue", async f =>
{
    f.Seed(queued: true);
    using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
    var guards = 0;
    var run = f.Run(f.Request with { InterruptOnFailure = true, MaySubmit = false }, Noop,
        () => { if (++guards == 2) caller.Cancel(); return Task.CompletedTask; }, caller.Token);
    Check(await Failure(run) is OperationCanceledException && f.Interrupts == 1 && f.Prompts == 0,
        "Cancellation after exact queue read did not clean original input");
});
await Case("recovery-existing-input-timeout", async f =>
{
    f.Seed();
    using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
    var guards = 0;
    var error = await Failure(f.Run(f.Request with { InterruptOnFailure = true, MaySubmit = false }, Noop,
        () => { if (++guards == 2) caller.CancelAfter(TimeSpan.FromMilliseconds(150)); return Task.CompletedTask; }, caller.Token));
    Check(error is OperationCanceledException && f.Interrupts == 1 && f.Prompts == 0 && f.ModelWrites == 0 && f.InstructionWrites == 0,
        "Recovery replaced input/model/instructions instead of interrupting original chat");
    Check(f.Messages[0]?["id"]?.GetValue<string>() == f.Request.InputId && f.Messages[0]?["text"]?.GetValue<string>() == f.Request.Context,
        "Recovery changed historical input/context");
});
await Case("model-error-first-read", async f =>
{
    f.Seed(); f.AddAnswer(error: true);
    Check(await Failure(f.Run(f.Request with { InterruptOnFailure = true, MaySubmit = false }, Noop, Noop, token)) is ReadOnlyChatModelFailureException &&
        f.Interrupts == 1 && f.Prompts == 0, "Validated existing failed input not cleaned");
});
await Case("partial-read-does-not-own", async f =>
{
    f.Seed(); f.FailInbox = true;
    Check(await Failure(f.Run(f.Request with { InterruptOnFailure = true, MaySubmit = false }, Noop, Noop, token)) is HttpRequestException &&
        f.Interrupts == 0 && f.Prompts == 0, "Partial history without queue validation authorized cleanup");
});
await Case("existing-answer-success", async f =>
{
    f.Seed(); f.AddAnswer();
    Check(await f.Run(f.Request with { InterruptOnFailure = true, MaySubmit = false }, Noop, Noop, token) == "final answer",
        "Early answer/commentary semantics changed");
    Check(f.Interrupts == 0 && f.Prompts == 0 && f.ModelWrites == 0 && f.InstructionWrites == 0, "Success caused cleanup/write");
});
await Case("cleanup-failure-original-error", async f =>
{
    f.Seed(); f.FailInterrupt = true;
    var original = new InvalidOperationException("original guard failure"); var guards = 0;
    using var logs = new StringWriter(); using var listener = new TextWriterTraceListener(logs);
    Trace.Listeners.Add(listener);
    try
    {
        var error = await Failure(f.Run(f.Request with { InterruptOnFailure = true, MaySubmit = false }, Noop,
            () => ++guards == 2 ? Task.FromException(original) : Task.CompletedTask, token));
        Trace.Flush();
        Check(ReferenceEquals(error, original) && f.Interrupts == 1, "Cleanup replaced original exception");
        Check(logs.ToString().Contains("Read-only interruption cleanup failed: HttpRequestException", StringComparison.Ordinal) &&
            !logs.ToString().Contains(Fixture.NativeId, StringComparison.Ordinal) && !logs.ToString().Contains("PRIVATE_PROVIDER_DETAIL", StringComparison.Ordinal),
            "Cleanup failure missing sanitized diagnostic");
    }
    finally { Trace.Listeners.Remove(listener); }
});
await Case("cleanup-budget-original-error", async f =>
{
    f.Seed(); f.HoldInterrupt = true;
    var original = new InvalidOperationException("run failed before bounded cleanup"); var guards = 0;
    var elapsed = Stopwatch.StartNew();
    var run = f.Run(f.Request with { InterruptOnFailure = true, MaySubmit = false }, Noop,
        () => ++guards == 2 ? Task.FromException(original) : Task.CompletedTask, token);
    await f.InterruptEntered.Task.WaitAsync(token);
    Check(!run.IsCompleted, "Cleanup did not await held response");
    Check(ReferenceEquals(await Failure(run), original) && f.Interrupts == 1 && elapsed.Elapsed >= TimeSpan.FromSeconds(14) && elapsed.Elapsed < TimeSpan.FromSeconds(30),
        "Cleanup did not honor independent bounded budget/preserve original error");
});

foreach (var invalid in new[] { "invalid-argument", "unknown-chat", "early-guard", "moved-chat", "native-id", "permissions", "instructions", "model", "foreign-input", "foreign-context", "foreign-queue", "native-tool", "invalid-tools", "missing-recovery-input" })
    await Case(invalid, async f =>
    {
        f.Seed(); var request = f.Request with { InterruptOnFailure = true, MaySubmit = false };
        Func<Task> guard = Noop;
        switch (invalid)
        {
            case "invalid-argument": request = request with { Directory = "relative" }; break;
            case "unknown-chat": request = request with { ChatId = Guid.NewGuid() }; break;
            case "early-guard": guard = () => Task.FromException(new ReadOnlyChatGuardException("early")); break;
            case "moved-chat": f.NativeDirectory = Path.GetDirectoryName(f.Request.Directory)!; break;
            case "native-id": f.ReportedNativeId = "ses_foreign"; break;
            case "permissions": f.Permissions[0]!["effect"] = "allow"; break;
            case "instructions": f.Instructions = "foreign contract"; break;
            case "model": f.Model["id"] = "foreign"; break;
            case "foreign-input": f.Messages[0]!["id"] = "foreign"; break;
            case "foreign-context": f.Messages[0]!["text"] = "foreign"; break;
            case "foreign-queue": f.Queue.Add(new System.Text.Json.Nodes.JsonObject { ["type"] = "user", ["id"] = "foreign", ["payload"] = new System.Text.Json.Nodes.JsonObject { ["text"] = "foreign" } }); break;
            case "native-tool": f.Messages.Add(new System.Text.Json.Nodes.JsonObject { ["type"] = "shell" }); break;
            case "invalid-tools": request = request with { Tools = [new("INVALID", "invalid tool", new(), (_, _) => Task.FromResult("unused"))] }; break;
            case "missing-recovery-input": f.Messages.Clear(); break;
        }
        Check(await Failure(f.Run(request, Noop, guard, token)) is ReadOnlyChatGuardException, invalid + ": expected guard rejection");
        Check(f.Interrupts == 0 && f.Prompts == 0 && f.ModelWrites == 0 && f.InstructionWrites == 0,
            invalid + ": unproven ownership caused native mutation");
    });

foreach (var changed in new[] { "directory", "native-id", "contract", "input", "queue", "permissions", "model", "missing-input" })
    await Case("cleanup-rechecks-" + changed, async f =>
    {
        f.Seed(); var guards = 0;
        var original = new InvalidOperationException("failed after own input was observed");
        var error = await Failure(f.Run(f.Request with { InterruptOnFailure = true, MaySubmit = false }, Noop, () =>
        {
            if (++guards != 2) return Task.CompletedTask;
            switch (changed)
            {
                case "directory": f.NativeDirectory = Path.GetDirectoryName(f.Request.Directory)!; break;
                case "native-id": f.ReportedNativeId = "ses_foreign"; break;
                case "contract": f.Instructions = "changed"; break;
                case "input": f.Messages[0]!["text"] = "foreign"; break;
                case "queue": f.Seed(queued: true); f.Queue[0]!["id"] = "foreign"; break;
                case "permissions": f.Permissions[0]!["effect"] = "allow"; break;
                case "model": f.Model["id"] = "changed"; break;
                case "missing-input": f.Messages.Clear(); break;
            }
            return Task.FromException(original);
        }, token));
        Check(ReferenceEquals(error, original) && f.Interrupts == 0 && f.Prompts == 0,
            "Cleanup interrupted changed/foreign context or replaced original failure");
    });

await Case("max-model-variant", async f =>
{
    var request = f.Request with { Model = "p/" + new string('m', 254), Variant = new string('v', 128), InterruptOnFailure = true };
    f.CompletePrompt = true;
    Check(await f.Run(request, Noop, Noop, token) == "final answer" && f.Prompts == 1 && f.Interrupts == 0,
        "256/128 accepted values did not reach actual POST/model checks");
    Check(f.Model["id"]?.GetValue<string>() == request.Model[2..] && f.Model["variant"]?.GetValue<string>() == request.Variant,
        "Accepted model/variant changed on wire");
    Check(f.Instructions == request.Instructions, "Canonical instructions changed");
});
foreach (var invalid in new[] { "model257", "variant129" })
    await Case(invalid, async f =>
    {
        var request = f.Request with { InterruptOnFailure = true };
        request = invalid == "model257" ? request with { Model = "p/" + new string('m', 255) } : request with { Variant = new string('v', 129) };
        Check(await Failure(f.Run(request, Noop, Noop, token)) is ReadOnlyChatGuardException && f.Connects == 0 && f.Prompts == 0 && f.Interrupts == 0,
            "Oversize value reached native run");
    });

await File.WriteAllTextAsync(Path.Combine(output, "result.json"), System.Text.Json.JsonSerializer.Serialize(new { passed = results, paidModelCalls = 0 }), token);
Console.WriteLine("PASS controlled HTTP + actual SessionManagement/SQLite registry. Evidence: " + output);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
