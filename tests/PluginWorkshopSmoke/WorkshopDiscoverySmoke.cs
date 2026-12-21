using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Workshop;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

// Workshop authority/policy test. Controlled SDK double, NOT proof of the host HTTP guards:
// those are exercised by PluginDiscoverySmoke and the offline contract integration profile.
internal static class WorkshopDiscoverySmoke
{
    internal static async Task RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(1)); var token = deadline.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/plugin-workshop", "discovery-" + Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "source-owner"); var folder = Path.Combine(root, "plugins/source-only"); Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), """{"id":"source-only","name":"Editable source, not installed","version":"1.0.0","apiVersion":1,"contributions":[]}""", token);
        var project = Project.Create("Source owner", root);
        var owners = new WorkshopOwners(new Projects(project), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workshop:TodoGraphDirectory"] = Path.GetFullPath(".") }).Build());
        var catalog = new WorkshopPluginCatalog(owners); var api = new PublicApi(Guid.NewGuid()); var live = true; var authorityCalls = 0;
        WorkshopFileTools Tools(int version = 2) => new(catalog, Path.Combine(output, "receipts"), ct =>
        { ct.ThrowIfCancellationRequested(); authorityCalls++; if (!live) throw new UnauthorizedAccessException("Stopped assignment"); return Task.FromResult<IDisposable>(new Nothing()); },
            (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, publicApi: api, toolVersion: version);
        await using var tools = Tools();
        await using var bridge = new WorkshopClientMcp("fixture", "owner", tools, token, 2);
        Task<JsonObject> Call(string name, JsonObject arguments, string caller = "owner") => bridge.CallAsync(new JsonObject
        { ["name"] = name, ["arguments"] = arguments, ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = caller } }, token);
        JsonObject ReadArgs(string operation = "comments.list") => new() { ["pluginId"] = "runtime-only", ["operationId"] = operation, ["contractVersion"] = "1.0", ["projectId"] = api.Target.ToString(), ["arguments"] = new JsonObject { ["directory"] = "owned" } };
        static string Text(JsonObject response) => response["content"]![0]!["text"]!.GetValue<string>();
        static void Ok(JsonObject response) => Check(!response["isError"]!.GetValue<bool>(), Text(response));
        var source = await Call("plugin_catalog", new()); Ok(source);
        Check(Text(source).Contains("source-only") && !Text(source).Contains("runtime-only"), "Source catalogue must remain distinct from runtime.");
        var runtime = await Call("plugin_runtime_catalog", new()); Ok(runtime);
        Check(Text(runtime).Contains("runtime-only") && !Text(runtime).Contains("source-only") && api.LastProject is null, "No implicit source/storage project target.");
        var detail = await Call("plugin_runtime_catalog", new() { ["pluginId"] = "runtime-only", ["projectId"] = api.Target.ToString() }); Ok(detail);
        Check(api.LastProject == api.Target && Text(detail).Contains("comments.list"), "Explicit target and actual SDK descriptor forwarded.");
        var read = await Call("plugin_api_read", ReadArgs()); Ok(read);
        Check(Text(read).Contains("sdk-result") && api.LastProject != project.Id, "Read uses SDK result and explicit target, not source owner.");
        var before = authorityCalls; var sdkBefore = api.Calls;
        Check((await Call("plugin_api_read", ReadArgs(), "foreign"))["isError"]!.GetValue<bool>() && authorityCalls == before && api.Calls == sdkBefore, "Foreign native caller rejected before authority/SDK.");
        foreach (var field in new[] { "url", "path", "method", "headers" })
        {
            var injected = ReadArgs(); injected[field] = "escape";
            Check((await Call("plugin_api_read", injected))["isError"]!.GetValue<bool>() && api.Calls == sdkBefore, "Caller transport injection rejected before SDK: " + field);
        }
        Check((await Call("plugin_api_read", ReadArgs("comments.write")))["isError"]!.GetValue<bool>(), "Mutating SDK refusal is not converted to successful empty data.");
        api.Disabled = true;
        Check((await Call("plugin_api_read", ReadArgs()))["isError"]!.GetValue<bool>(), "Disabled target remains explicit error."); api.Disabled = false;
        var foreign = ReadArgs(); foreign["projectId"] = project.Id.ToString();
        Check((await Call("plugin_api_read", foreign))["isError"]!.GetValue<bool>(), "Source owner does not authorize a foreign runtime target.");
        live = false; sdkBefore = api.Calls;
        Check((await Call("plugin_runtime_catalog", new()))["isError"]!.GetValue<bool>() && api.Calls == sdkBefore, "Stopped assignment denied before runtime read."); live = true;
        await using (var legacy = new WorkshopClientMcp("old-fixture", "owner", tools, token, 1))
        {
            var refused = await legacy.CallAsync(new JsonObject { ["name"] = "plugin_runtime_catalog", ["arguments"] = new JsonObject(), ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = "owner" } }, token);
            Check(refused["isError"]!.GetValue<bool>() && api.Calls == sdkBefore, "Old MCP bridge cannot silently acquire new tools.");
        }
        var legacyContext = new JsonObject { ["userAction"] = new JsonObject { ["pluginId"] = "plugin-workshop", ["source"] = "WorkshopChat" },
            ["approvedContext"] = new JsonObject { ["authoring"] = new JsonObject { ["version"] = 1, ["directory"] = root } } };
        Check(WorkshopPluginDiscovery.Version(legacyContext.ToJsonString()) == 1, "Unpinned saved intent stays legacy.");
        var oldNames = new[] { "plugin_catalog", "owner_rules", "plugin_files", "plugin_read", "plugin_write", "create_plugin", "plugin_verify" };
        Check(WorkshopClientMcp.ToolNamesFor(1).SequenceEqual(oldNames), "Exact old seven-tool set preserved.");
        var oldPolicy = WorkshopAuthoring.PermissionRules(oldNames.Select(name => "old_" + name));
        var recoveredPolicy = WorkshopAuthoring.PermissionRules(WorkshopClientMcp.ToolNamesFor(WorkshopPluginDiscovery.Version(legacyContext.ToJsonString())).Select(name => "old_" + name));
        Check(JsonNode.DeepEquals(oldPolicy, recoveredPolicy), "Exact old native policy preserved.");
        var row = new DevelopmentAssignmentRecord { RequestId = Guid.NewGuid(), ContextJson = legacyContext.ToJsonString() };
        using var native = new PolicyConnection(root);
        var prefix = WorkshopClientMcp.NameFor(native.NativeSessionId, row.RequestId) + "_";
        native.Policy = WorkshopAuthoring.PermissionRules(oldNames.Select(name => prefix + name));
        // Exercise the production native-policy reader, not only a comparison of generated arrays.
        var demand = typeof(WorkshopAuthoring).GetMethod("DemandCurrentPermissionsAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Task Policy() => (Task)demand.Invoke(null, [native, row, token])!;
        await Policy();
        native.Policy = WorkshopAuthoring.PermissionRules(WorkshopClientMcp.ToolNamesFor(2).Select(name => prefix + name));
        await Refused(Policy);
        legacyContext["approvedContext"]!["pluginDiscovery"] = WorkshopPluginDiscovery.Pin();
        var screenGuide = legacyContext["approvedContext"]!["pluginDiscovery"]!["instructions"]!.GetValue<string>();
        Check(screenGuide.Contains("project.content") && screenGuide.Contains("/projects/<projectId>/content") &&
            screenGuide.Contains("without a fabricated") && screenGuide.Contains("does not replace the default project route"),
            "Initial pinned author guidance describes the actual project-content entry, scope and staged-cutover limit before use.");
        Check(screenGuide.Contains("IPluginPublicApi.CommandAsync") && screenGuide.Contains("NOT a workshop/model command tool") &&
            screenGuide.Contains("PluginCommandOutcomeUnknownException") && screenGuide.Contains("NEVER automatically resend") &&
            screenGuide.Contains("required string requestId (format uuid)"), "Initial instructions describe command SDK limits and unknown-outcome recovery without granting a command tool.");
        Check(WorkshopPluginDiscovery.Version(legacyContext.ToJsonString()) == 2 && WorkshopClientMcp.ToolNamesFor(2).Except(oldNames).ToHashSet().SetEquals(["plugin_runtime_catalog", "plugin_api_read"]), "New assignment pins exactly two additive controlled tools.");
        row.ContextJson = legacyContext.ToJsonString(); await Policy();
        var earlierV2 = (JsonObject)legacyContext.DeepClone(); earlierV2["approvedContext"]!["pluginDiscovery"]!["instructions"] = "Earlier host-pinned v2 guide. Preserve this exact historical intent.";
        var historical = earlierV2.ToJsonString(); row.ContextJson = historical; await Policy();
        Check(WorkshopPluginDiscovery.Version(historical) == 2 && earlierV2.ToJsonString() == historical, "A revised guide neither invalidates nor rewrites an older v2 intent or changes its tools.");
        // Continuation metadata must not select a different tool set or upgrade the pinned policy.
        legacyContext["workshopContinuation"] = new JsonObject { ["step"] = 1 }; row.ContextJson = legacyContext.ToJsonString(); await Policy();
        row.ContextJson = JsonNode.Parse(row.ContextJson)!.ToJsonString(); await Policy(); // durable recovery round trip
        Check(JsonNode.Parse(row.ContextJson)!["approvedContext"]!["pluginDiscovery"]!["instructions"]!.GetValue<string>() == screenGuide,
            "Continuation and durable recovery retain the same project-content instructions, without upgrading historical intents.");
        native.Policy = WorkshopAuthoring.PermissionRules(oldNames.Select(name => prefix + name)); await Refused(Policy);
        var withHistory = (JsonObject)legacyContext.DeepClone();
        withHistory["approvedContext"]!["historyAccess"] = new JsonObject { ["version"] = 1, ["priorTurnCount"] = 1, ["instructions"] = WorkshopConversation.Guide };
        row.ContextJson = withHistory.ToJsonString();
        native.Policy = WorkshopAuthoring.PermissionRules(WorkshopClientMcp.ToolNamesFor(2).Select(name => prefix + name)); await Refused(Policy);
        native.Policy = WorkshopAuthoring.PermissionRules(WorkshopClientMcp.ToolNamesForContext(row.ContextJson).Select(name => prefix + name)); await Policy();
        Check(WorkshopClientMcp.ToolNamesForContext(row.ContextJson).Except(WorkshopClientMcp.ToolNamesFor(2)).SequenceEqual(["conversation_history"]), "History is one independently pinned read tool, not a discovery v2 authority upgrade");
        row.ContextJson = legacyContext.ToJsonString(); await Refused(Policy);
        var rules = ""; var offset = 0;
        // Use a fresh lease after the legacy bridge disposed its shared tools.
        await using var recovered = Tools();
        do { var page = JsonSerializer.SerializeToNode(await recovered.RulesAsync(project.Id.ToString(), token, offset))!; rules += page["text"]!.GetValue<string>(); if (page["nextOffset"] is null) break; offset = page["nextOffset"]!.GetValue<int>(); } while (true);
        Check(rules.Contains(WorkshopPluginDiscovery.Guide) && rules.Contains("interface IPluginPublicApi") && rules.Contains("ContributionSlotController") && rules.Contains("RemarkSourceConnection"), "Recovery owner_rules supplies actual public SDK, dynamic UI registration contracts and pinned canonical guidance before edits.");
        Check(rules.Contains("PendingFactsAsync") && rules.Contains("external-chat-pending-facts-v1") && rules.Contains("SourcesIncomplete"),
            "Actual paginated recovery owner_rules delivers pending-facts SDK and fail-closed contract before use.");
        Check(rules.Contains("interface IGitWorktreeMembershipReader") && rules.Contains("No completed result is cached") &&
            rules.Contains("not an atomic path lease") && rules.Contains("does not cancel others"),
            "Actual pre-work/recovery owner_rules supplies shared membership SDK, freshness, permission and cancellation limits before use.");
        Check(rules.Contains("registerTooltip") && rules.Contains("tg-tooltip") && rules.Contains("native top layer") && rules.Contains("Hover/focus, Escape"),
            "Actual pre-work/recovery owner_rules supplies the black tooltip SDK, registration/usage and top-layer lifecycle without adding host DOM or permission bypasses.");
        Check(rules.Contains(WorkshopPluginDiscovery.ConcurrencyGuide) && rules.Contains("owner-wide") && rules.Contains("concurrent API requests AND background workers") && rules.Contains("one result") && rules.Contains("release acquired slots in finally"),
            "Actual pre-write/recovery owner_rules delivers bounded resource concurrency, per-item results and lifecycle limits for every plugin before use.");
        Check(rules.Contains("Первый вход в настраиваемую возможность") && rules.Contains("подключение/доступ → источник или объект → проверяемый результат") &&
            rules.Contains("Независимые") && rules.Contains("без ненужной настройки"),
            "Actual pre-write/recovery owner_rules delivers scenario-first guided setup without forcing independent features through onboarding.");
        Check(rules.Contains("После завершения первичной настройки") && rules.Contains("вкладке «Настройки»") && rules.Contains("не только"),
            "Actual pre-write/recovery owner_rules distinguishes durable first-run setup from the returning working screen and settings tab.");
        foreach (var version in new[] { WorkshopPluginDiscovery.LegacyVersion, WorkshopPluginDiscovery.CurrentVersion })
        {
            var descriptor = WorkshopClientMcp.Catalog(version)["tools"]!.AsArray().Single(item => item!["name"]!.GetValue<string>() == "owner_rules")!["description"]!.GetValue<string>();
            Check(descriptor.Contains("bounded owner-wide resource concurrency") && descriptor.Contains("API/workers") && descriptor.Contains("continuation/recovery"),
                "Actual tool descriptor advertises pre-work/recovery concurrency guidance without upgrading either legacy or current tool authority.");
        }
        Check(rules.Contains("Task<JsonObject> CommandAsync") && rules.Contains("sealed record PluginPublicCommandContext") &&
            rules.Contains("PluginCommandOutcomeUnknownException") && rules.Contains("root invocation is refused"),
            "Actual pre-work/recovery owner_rules includes the command SDK, host attribution, refusal and reconciliation contract.");
        Check(rules.Contains("hostAdmission: \"application-command-v1\"") && rules.Contains("PluginPublicCommandContext.HostAdmission") &&
            rules.Contains("not replace it with a voluntary local check") && rules.Contains("long-lived activity after ACK/restart"),
            "Actual pre-work/recovery owner_rules delivers mandatory host admission, non-import boundary and its lifecycle limits.");
        Check(rules.Contains("interface IPluginWorktreeMutationGuard") && rules.Contains("sealed record WorktreeMutationContext") &&
            rules.Contains("worktree-mutation-guard-v1") && rules.Contains("Dispose NEVER") && rules.Contains("does NOT establish installed SM cutover"),
            "Actual pre-work/recovery owner_rules delivers owner guard SDK, host-only lifetime and uninstalled cutover boundary before use.");
        Check(rules.Contains("existing launch binding BEFORE native callback") && rules.Contains("without changing selection revision") &&
            rules.Contains("Do not clear pins") && rules.Contains("checked quiescent transition"),
            "Actual pre-work/recovery owner_rules delivers durable guard obligation and refuses manual owner/root bypass before use.");
        Check(rules.Contains("interface IPluginWorktreeMutations") && rules.Contains("interface IWorktreeMutationAdmission") &&
            rules.Contains("caller-GENERATION-bound") && rules.Contains("CALLBACK token") && rules.Contains("BEFORE slot drain") &&
            rules.Contains("NOT a plugin import") && rules.Contains("not production binding/Git admission"),
            "Actual pre-work/recovery owner_rules delivers consumer generation/cancellation SDK and the unimplemented production-policy boundary before use.");
        Check(rules.Contains("ONE host-owned") && rules.Contains("consent/incarnation/HEAD/absence/journal") &&
            rules.Contains("Normal receipt reconciliation stays read-only") && rules.Contains("not an atomic start lock"),
            "Actual pre-work/recovery owner_rules delivers host-owned lease transfer and preserves consumer safety/reconciliation without claiming ProcessRun atomicity.");
        Check(rules.Contains("sealed record ApplicationLaunchCommands") && rules.Contains("sealed record ApplicationLaunchCommandAction") &&
            rules.Contains("SAME catalog/binding") && rules.Contains("NEVER managed engine/provider exports") && rules.Contains("launchCommandContracts"),
            "Actual pre-work/recovery owner_rules delivers inert command-only catalog SDK and non-engine/permission/cutover limits before use.");
        Check(rules.Contains("application-launch-recovery-v1") && rules.Contains("ApplicationLaunchRecoveryCheck") && rules.Contains("not consent or a claim-release API"),
            "Actual owner_rules delivers addressed legacy evidence contract without granting a human reply/DB-write capability.");
        try { await ((IPluginPublicApi)api).CommandAsync("runtime-only", "command.run", "1.0", api.Target, new(), JsonSerializer.SerializeToElement(new { requestId = Guid.NewGuid() }), token); throw new Exception("Old implementation acquired command support."); }
        catch (NotSupportedException) { }
        Check(rules.Contains("project.content") && rules.Contains("/projects/<projectId>/content"), "Actual paginated owner_rules delivers project screen guidance before source edits and on recovery.");
        Check(rules.Contains("Context scopes v1") && rules.Contains("export function contributionContext(value)") &&
            rules.Contains("requiredContextFields") && rules.Contains("file.version.id") && rules.Contains("not a background snapshot worker"),
            "Actual pre-work/recovery owner_rules supplies project/file scope and its limits, not a promise of migrated views or background workers.");
        var normalizedRules = rules.Replace('\\', '/');
        Check(normalizedRules.Contains("src/Plugins/UI/navigation.mjs") && rules.Contains("export function navigateContribution(element, intent)") &&
            rules.Contains("Boolean means a compatible current host handled") && rules.Contains("NOT that routing") && rules.Contains("unsupported/invalid/unhandled"),
            "Actual delivered navigation SDK documents handler boolean versus routing success, before author use/recovery.");
        Check(normalizedRules.Contains("src/Modules/Contracts/Plugins/PluginImportSnapshots.cs") && rules.Contains("interface IPluginImportSnapshots") &&
            rules.Contains("explicitly assigned by the trusted updater") && rules.Contains("No assignment means null Describe") && rules.Contains("No export, filesystem or grant API"),
            "Actual delivered import SDK is caller-bound assigned read-only knowledge, not author provisioning or direct storage access.");
        var runtimePath = Path.GetFullPath("docs/isolated-plugin-runtime.md");
        var runtimeHeading = "## Read-only instructions: " + runtimePath.Replace('\\', '/') + "\n";
        var runtimeStart = normalizedRules.IndexOf(runtimeHeading, StringComparison.Ordinal);
        Check(runtimeStart >= 0, "Actual canonical runtime document must be delivered by owner_rules before a source write.");
        runtimeStart += runtimeHeading.Length;
        var runtimeEnd = rules.IndexOf("\n\n## Read-only instructions: ", runtimeStart, StringComparison.Ordinal);
        var deliveredRuntime = rules[runtimeStart..(runtimeEnd < 0 ? rules.Length : runtimeEnd)];
        var canonicalRuntime = await File.ReadAllTextAsync(runtimePath, token);
        Check(deliveredRuntime.TrimStart('\uFEFF') == canonicalRuntime.TrimStart('\uFEFF') &&
            deliveredRuntime.Contains("AddPluginSharedLibrary") && deliveredRuntime.Contains("AssemblyInformationalVersion") &&
            deliveredRuntime.Contains("PluginSharedLibraryCompatibility") && deliveredRuntime.Contains("UseInternalServiceProvider") &&
            deliveredRuntime.Contains("major/minor") && deliveredRuntime.Contains("PublicKeyToken") &&
            deliveredRuntime.Contains("PackageReference/restore capability"),
            "Paginated SDK delivery must include the actual complete common-library runtime policy, not a guide/source string substitute.");
        Check(rules.Contains(WorkshopPluginDiscovery.SharedLibraryGuide) && WorkshopPluginDiscovery.CurrentVersion == 2 &&
            WorkshopClientMcp.ToolNamesFor(1).SequenceEqual(oldNames), "Policy knowledge does not upgrade old native authority or tool versions.");
        var sourcePackage = (await catalog.PluginsAsync(token)).Single(item => item.Id == "source-only");
        var knowledgeWrite = await recovered.WriteAsync(Guid.NewGuid(), sourcePackage.Key, "common-library-notes.md", "absent",
            "Read canonical host compatibility policy before writing. No author registration, restore, EF fixture or installation grant.", token);
        Check(knowledgeWrite.State == "Completed" && File.Exists(Path.Combine(sourcePackage.Directory, "common-library-notes.md")),
            "A real controlled source write follows complete canonical policy delivery; knowledge is not a runtime capability grant.");
        api.Wait = true;
        var pending = recovered.ApiReadAsync("runtime-only", "comments.list", "1.0", api.Target, new JsonObject(), token);
        await api.Started.Task.WaitAsync(token); await recovered.DisposeAsync();
        try { await pending; throw new Exception("Revocation did not cancel SDK read."); } catch (OperationCanceledException) { }
        Check(api.Cancelled, "Read cancellation belongs to tool/assignment lifetime.");
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, controlledSdk = true, oldExactPolicy = true, currentVersion = 2, noNativePrompts = true }), token);
        Console.WriteLine("PASS workshop discovery policy/authority, explicit targets, cancellation, old-intent compatibility and recovery SDK instructions (controlled SDK, not host HTTP proof). " + output);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task Refused(Func<Task> call)
    { try { await call(); } catch (UnauthorizedAccessException) { return; } throw new Exception("Unexpected policy widening/weakening accepted."); }
    private sealed class Nothing : IDisposable { public void Dispose() { } }
    private sealed class PolicyConnection : IRegisteredChatConnection
    {
        public JsonArray Policy = new();
        public HttpClient Client { get; }
        public PolicyConnection(string directory) => Client = new(new PolicyHandler(this, directory)) { BaseAddress = new Uri("http://fixture.invalid/") };
        public string NativeSessionId => "ses_exact_policy";
        public Guid ChatId => Guid.Empty;
        public string Version => "controlled";
        public int ProcessId => 1;
        public void Dispose() => Client.Dispose();
        private sealed class PolicyHandler(PolicyConnection owner, string directory) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(new JsonObject { ["data"] = new JsonObject { ["id"] = owner.NativeSessionId, ["location"] = new JsonObject { ["directory"] = directory }, ["permissions"] = owner.Policy.DeepClone() } }.ToJsonString(), System.Text.Encoding.UTF8, "application/json") });
        }
    }
    private sealed class PublicApi(Guid target) : IPluginPublicApi
    {
        public Guid Target => target;
        public Guid? LastProject; public int Calls; public bool Disabled, Wait, Cancelled;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<JsonObject> CatalogAsync(Guid? projectId, CancellationToken token)
        { Calls++; LastProject = projectId; return Task.FromResult(new JsonObject { ["plugins"] = new JsonArray(new JsonObject { ["id"] = "runtime-only" }), ["slots"] = new JsonArray("project.tab", "worktree.panel") }); }
        public Task<JsonObject> DescribeAsync(string pluginId, Guid? projectId, CancellationToken token)
        { Calls++; LastProject = projectId; return Task.FromResult(new JsonObject { ["id"] = pluginId, ["api"] = new JsonObject { ["contractVersion"] = "1.0", ["operationId"] = "comments.list" } }); }
        public async Task<JsonObject> ReadAsync(string pluginId, string operationId, string contractVersion, Guid? projectId, JsonObject arguments, CancellationToken token)
        {
            Calls++; LastProject = projectId;
            if (Disabled || projectId != target || operationId != "comments.list") throw new UnauthorizedAccessException("Disabled/foreign/mutating controlled SDK refusal");
            if (Wait) { Started.TrySetResult(); try { await Task.Delay(Timeout.Infinite, token); } catch (OperationCanceledException) { Cancelled = true; throw; } }
            return new JsonObject { ["body"] = "sdk-result" };
        }
    }
    private sealed class Projects(Project project) : IProjectRepository
    {
        public Task<IReadOnlyList<Project>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<Project>>([project]);
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken token) => Task.FromResult<Project?>(id == project.Id ? project : null);
        public Task AddAsync(Project value, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListRepositoryAndWorktreeDirectoriesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([project.FullPath]);
        public Task<IReadOnlyList<ProjectTask>?> ListTasksAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlyList<ProjectTask>?>(null);
        public Task SaveChangesAsync(CancellationToken token) => Task.CompletedTask;
    }
}
