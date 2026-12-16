using System.Text.Json.Nodes;

namespace TodoGraph.Api.Workshop;

/// <summary>Pinned per intent. Absence means the exact pre-discovery tool policy, never latest.</summary>
public static class WorkshopPluginDiscovery
{
    public const int LegacyVersion = 1;
    public const int CurrentVersion = 2;
    public static int Version(string context)
    {
        var pin = JsonNode.Parse(context)?["approvedContext"]?["pluginDiscovery"];
        if (pin is null) return LegacyVersion;
        // Tool authority is versioned; guidance is the immutable text already saved in THAT intent.
        // A later guide revision must not invalidate or rewrite a prior v2 assignment. OpenAsync
        // separately binds the complete context to its exact persisted host assignment/source turn.
        if (pin["toolVersion"] is not JsonValue value || !value.TryGetValue<int>(out var version) || version != CurrentVersion ||
            pin["instructions"]?.GetValue<string>() is not { Length: > 0 and <= 16384 })
            throw new UnauthorizedAccessException("Неизвестная или изменённая закреплённая версия plugin discovery. Старое поручение не обновлено автоматически.");
        return version;
    }
    public static JsonObject Pin() => new() { ["toolVersion"] = CurrentVersion, ["instructions"] = Guide };
    public const string SharedLibraryGuide = """
        Common-library compatibility is HOST-COMPOSITION POLICY, not a plugin SDK capability or permission.
        Only explicitly approved simple public third-party Type anchors from already-loaded Default/noncollectible
        external assemblies may be shared. Private/collectible/dynamic/generic or plugin/SDK-dependent anchors
        are refused. For shared requests, exact NuGet package ID, patch/prerelease and host assembly identity must match;
        AssemblyInformationalVersion supplies package version, not AssemblyVersion alone (+build metadata is
        ignored). Root DLL presence, manifest dependencies and source grants do not approve sharing. Never
        auto-share all root libraries or move private providers/models/DbContext/services/data into root.
        Inert .deps.json/PE inventory, active target, runtime asset and identity admission happen BEFORE any
        author DLL executes (including load/constructor/ConfigureServices). Missing, ambiguous or mismatched
        metadata is refused as PluginSharedLibraryCompatibility: rebuild against host-approved exact libraries
        through a supported build path, or request a separately approved standard host-policy update. Do not
        forge metadata, silently unify versions, strip required libraries/lifecycle, use private/root-DI fallback
        or clear framework caches/meters by reflection to manufacture PASS. Private generation collection checks
        remain mandatory. For EF, generation-local UseInternalServiceProvider remains required; shared code is
        not permission for a global model/provider cache of private types and is not proof of six collections.
        Unapproved promoted companions must have one admitted package-local private DLL and exact selected
        .deps/package/informational metadata. Only PRIVATE companion references allow bounded .NET forward
        binding: equal-or-newer AssemblyVersion within the same major/minor, with identical name/token/culture.
        This does not relax exact shared requests, allow an older private asset or enable Default fallback.
        AddPluginSharedLibrary is trusted root composition only, NOT ModuleContracts/plugin imports or a tool
        the author may call. Do not add an API-to-Host or plugin-to-Host implementation reference to use it.
        Read the supplied canonical docs/isolated-plugin-runtime.md before implementation and on recovery.
        Use that current runtime contract and the actual compatibility error for the approved rebuild/update
        path; do not invent a library-policy discovery endpoint or pretend the public API catalogue lists it.
        Runtime sharing does NOT grant PackageReference, restore, NuGet installation, extra compiler EF
        references or an EF fixture. The fixed bounded workshop verifier still has no EF runtime/business
        fixture and cannot promise EF business PASS. Its existing references/profiles/native permissions are
        unchanged; report a missing supported build/fixture explicitly, not a successful runtime or new grant.
        """;
    public const string ConcurrencyGuide = """
        Bounded concurrency is a design rule for EVERY plugin, especially heavy filesystem, Git, process,
        network and CPU work. Choose an explicit finite limit and bounded queue/backpressure BEFORE coding.
        The limit is owner-wide for the resource across concurrent API requests AND background workers;
        a per-request semaphore does not bound aggregate fan-out. Respect existing host budgets and project
        scope; this guidance grants no capability or permission and does not migrate unrelated plugins.
        Use existing managed workers, SemaphoreSlim, bounded Channel, or Parallel.ForEachAsync with explicit
        MaxDegreeOfParallelism. Do not launch an entire collection with unbounded Task.WhenAll/Promise.all
        or untracked fire-and-forget; async alone is not a limiter. For expensive disk scans start with one
        active item unless measurement justifies more; do not serialize every cheap independent read by dogma.
        Bound pending work too, coalesce duplicates and avoid starving other projects. Persist and publish
        one result or a small batch as soon as ready; a slow item or whole-batch timeout must not erase or
        hide completed results. Do not merely raise a global timeout. Distinguish queued from active in UI,
        preserve last-good values/timestamps/input, and keep independent controls usable.
        Apply cancellation/deadlines per work item, release acquired slots in finally, and own queue/worker
        shutdown and resources within the host-managed lifecycle. No leaked tasks/generations on stop/reload.
        Test a gated slow item with simultaneous API requests and background jobs: actual maximum active,
        incremental publication, fairness/backpressure, error/retry, cancellation and restart. Never blindly
        replay uncertain side effects. Read docs/plugin-development-and-self-improvement.md before changes
        and reread owner_rules on continuation/recovery. Original pinned intents/tool permissions stay intact.
        """;
    public const string Guide = """
        Plugin discovery v2 (pinned for initial execution, continuation and recovery): this extends the legacy
        guard's tool/manifest guidance, not its permissions. A plugin is a separate folder with plugin.json at
        its ROOT. id is the stable technical integration key; name is the readable display name, not a key.
        create_plugin creates source plus manifest, NEVER installation, activation or permission to execute.
        plugin_catalog lists editable SOURCE packages/owners; plugin_runtime_catalog lists RUNNING capabilities
        and actual supported UI slots, or describes one pluginId with its API contract, schemas and restrictions.
        Those catalogues answer different questions. Discover before integrating; never infer a public operation
        from an internal endpoint. Pass an explicit target projectId when needed, not the conversation storage
        project or source owner. Source access and workshop storage grant NO runtime target access.
        plugin_api_read accepts only pluginId, operationId, EXACT contractVersion, optional explicit projectId
        and arguments matching the declaration. No URL/path/method/headers, native HTTP or private DB/file fallback.
        Only declared readOnly GET with supported permissions is callable. Host rechecks current caller, target,
        ownership, disabled/dependencies and version at dispatch; discovery is not authorization. Unavailability
        is explicit, not an empty successful result; report the reason and supported recovery/connection path.
        A compatible installed-plugin SDK separately offers IPluginPublicApi.CommandAsync for declared project
        POST operations with readOnly=false and requestSchema. This is NOT a workshop/model command tool:
        plugin_api_read remains read-only, root invocation is refused, no plugin_api_command tool is granted.
        Use only actual discovered command support. Body is JsonElement, <=64KiB/depth16, with a nonempty UUID
        requestId and no projectId override; URI arguments remain bounded primitives. The host binds caller,
        body digest and exact declaration to the actual target generation and attaches PluginPublicCommandContext
        as an HTTP feature. This attribution is NOT consent: the owner checks current bounded authority/input
        and persists idempotent RequestId receipts. On PluginCommandOutcomeUnknownException preserve the
        original address/input/RequestId and reconcile the owner's receipt; NEVER automatically resend or use
        a fresh ID. Neither cancellation nor an HTTP response proves rollback/completion. Unsupported permission
        declarations still fail closed. There is no global command, raw HTTP/shell or old-host fallback.
        The bounded public-read-json-v1 verifier does NOT verify command execution; use a separately approved
        actual-runtime fixture. SDK/source knowledge grants no installation, activation or new native permission.
        Independent application start/build commands use hostAdmission: "application-command-v1" on a
        controlled project POST. Required input: requestId UUID, directory string, expectedProfileVersion
        string, expectedBindingRevision integer. Current host enforces legacy/project/Git/mutation admission
        BEFORE the plugin callback and holds the short scope through response completion; the plugin must
        not replace it with a voluntary local check or request IApplicationCommandAdmission as an import.
        PluginPublicCommandContext.HostAdmission is supplied only by the host, never input. It is not consent,
        process ownership, a native receipt or protection of long-lived activity after ACK/restart. Missing
        host capability/old host is explicit refusal, not direct HTTP/shell/old-engine fallback. The limits
        hostAdmissionContracts list describes parser/enforcement support, not provider availability. Keep
        the ORIGINAL UUID/input on any uncertain outcome; even an explicit HTTP409 is not rollback proof.
        worktree-mutation-guard-v1 is a scoped owner export, not an import/tool; PluginId/exact Contract must match.
        Host pins contract/root in the existing launch binding BEFORE native callback, without changing selection revision.
        Restart/disabled/missing export never clear it; changing owner/root needs a checked quiescent transition.
        Do not clear pins or receipts manually. Source integration does NOT establish installed SM cutover.
        IPluginWorktreeMutations.ExecuteAsync is caller-GENERATION-bound for actual awaited mutation, not enqueue/consent/journal.
        Host chooses owner; consumer gets no guard/release. Use the CALLBACK token, not just worker stoppingToken.
        Shutdown signals cancellation BEFORE slot drain; host holds both generations through callback/finally/cleanup.
        Dispose NEVER sends Stop or releases early on cancellation; scoped reload waits or refuses publication.
        IWorktreeMutationAdmission is host-only, NOT a plugin import. Missing policy refuses without direct/shell fallback.
        One shared4active/0waiting budget covers API/workers including admission/cleanup. ITR-045's controlled fixture is
        not production binding/Git admission. ITR-046 deletion uses ONE host-owned repository lease; retain
        consent/incarnation/HEAD/absence/journal checks. No nested PluginGit.Lease; ProcessRun idle is not an atomic start lock.
        Normal receipt reconciliation stays read-only after removal. Native proof is not a bounded verifier profile:
        unsupported exports remain compile-only Partial/Blocked. Read canonical docs/SDK in owner_rules before use/recovery.
        launchCommands/application-launch-commands-v1 declares command-only owners in the SAME catalog/binding:
        guard export + admitted API refs + presentation, NEVER managed engine/provider exports or fake handles.
        application-launch-recovery-v1 is read-only original-owner evidence, not consent or a claim-release API.
        Plugin-owned data/meaning stay with their owner. A consumer discovers compatible API/contribution
        declarations, never guesses semantics by package ID/name or imports another package's implementation.
        Optional sources do not duplicate owner storage or transfer ordinary data via AInbox.
        Optional public reads do NOT require a manifest dependency: disabling/missing a source must not disable the
        consumer or unrelated features. Show unavailable source distinctly from confirmed empty comments.
        Declare dependencies only for genuinely mandatory lifecycle capabilities; never remove a required
        dependency/export to get PASS. Use IPluginPublicApi from ModuleContracts, never another package's classes.
        Optional manifest api is data-only {contractVersion,description,operations}; each operation declares
        id/description/method/path/context/readOnly/parameters/responseSchema/permissions; commands additionally
        require object requestSchema with required string requestId (format uuid). Use the supplied SDK
        and current runtime descriptors, including parameter location/schema, exact version and constraints.
        api.contractVersion is an explicit numeric version, independent of package/ABI version. Every path placeholder (including projectId) needs a required path
        parameter declaration; projectId itself comes only from host context, never arguments. Schemas support
        only type/description/properties/required/items/enum/format/additionalProperties, not $ref/oneOf/type
        unions. Primitive parameter binding is enforced; response schemas describe data, not full validation.
        UI belongs to the plugin and uses manifest contributions in actual host slots. project.tab is a tab
        inside the project; worktree.panel is a panel inside the worktree, not a global page or a popup.
        project.tab, worktree.tab and worktree.panel require a readable title (1–80 chars). Consult the runtime
        slot catalogue for context, placement and lifecycle; don't claim an unsupported older host slot works.
        Host owns layout/attach/detach; project.tab receives projectId/epoch/active, worktree.panel also directory.
        project.content owns the full contents at /projects/<projectId>/content: heading, navigation and sections
        belong to the plugin, not projected host forms. It receives projectId/epoch/active without a fabricated
        directory. This additive entry does not replace the default project route or install a package. Missing
        or disabled content never enables a legacy screen there; use the existing project/global plugin settings
        to recover. Consult the actual slot catalogue before targeting an older host. Loading must not write data.
        Context is not a permission. Cancel stale reads, preserve useful drafts, release listeners/resources on final unmount,
        respect inactive/context changes, use no arbitrary DOM/CSS injection or package-ID host exceptions.
        Register integrations dynamically through supported declarations and public host capabilities, not
        new host/consumer branches keyed by a specific package. Summary contributionSlots helps discover
        potential sources; inspect their actual declarations/contracts before consuming them. Use the fixed
        UI SDK todograph:ui/contributions.mjs and todograph:ui/remark-source.mjs when applicable; their source
        contracts are supplied by owner_rules. order is priority only (smaller first); ties use ordinal
        (pluginId,slot,element), not load order/display name. No allocated permanent positions, renumbering,
        user reorder or persisted preferences are implied. worktree.tab may declare optional aliases according
        to the runtime slot catalogue; canonical metadata validation rejects reserved/duplicate aliases.
        For current-worktree navigation use navigateContribution(element,{slot:'worktree.tab',alias,query?,
        fragment?}) from todograph:ui/navigation.mjs, whose actual source is supplied by owner_rules before use.
        The boolean reports compatible-handler acceptance, NOT successful navigation: true may include a
        handled refusal shown by the host; false means unsupported/invalid/unhandled, so retain input and
        show a local error. Host independently checks bounds, owning contribution, current context/lifetime,
        target availability and disabled state. No arbitrary URL, cross-project navigation or automatic enable.
        Use declared compatible aliases, never a hardcoded recipient ID. Read SDK bounds: alias1..64 excluding
        reserved aliases; query<=16 identifier keys (<=64 chars), string values<=1024, fragment<=256, aggregate
        <=4096; unknown fields, controls and address/reserved query keys are refused. A navigation request is
        not installation, activation, permission or a command to perform source-owned actions.
        When a plugin needs an explicitly assigned immutable migration/import snapshot, consult the supplied
        ModuleContracts.Plugins.IPluginImportSnapshots SDK (PluginImportSnapshots.cs). The private host binds
        the installed caller; DescribeAsync(importId,token) returns null when no import is assigned, NOT an
        empty archive. ReadAsync(importId,token) reads that assigned JSON with SourceId/Sha256 provenance.
        Assignment/provisioning belongs only to the trusted updater: authors cannot assign imports, select
        another recipient, pass a database/filesystem path, export another owner's storage or grant access.
        No assignment/export/filesystem/grant operation or workshop tool is added. Source discovery, snapshot
        metadata and successful reads give no installation/activation grant. If an assignment/capability is
        absent, report it and the supported updater/host path; no direct DB/file or native-provider fallback.
        Read owner_rules and current SDK BEFORE creation/editing and again on recovery. Backend requires explicit
        isolated-v1 with managed private DI/routes/workers, durable data separate from code, no escaped instances
        or fire-and-forget tasks. SessionManagement and AInbox HTTP remain their platform/external owners.
        owner_rules supplies read-only docs/todograph-plugins.md and docs/plugin-discovery.md plus actual SDK
        material; use those supplied copies rather than importing host implementation or guessing a contract.
        Bounded verification supports the dynamic data-only public-read-json-v1 profile, NOT a real provider
        implementation, installed data or business E2E. workshop.checks.json may add
        publicApis:[{profile:"public-read-json-v1",fixture:"fixtures/public-read.json"}]. That package-owned JSON
        contains {profile,provider,calls}; provider is an inert ABI-v1 manifest/API descriptor with explicit
        isolated-v1, no assembly, and no nonempty dependencies/exports/contributions. IDs, operations, numeric
        contract versions and bounded readOnly GET local routes come from this DATA, never executable hooks.
        Each call declares operationId,contractVersion,explicit projectId (null for global),arguments,count,
        statusCode,response. Use only fixture project11111111-1111-1111-1111-111111111111 when project-scoped.
        Each JSON response must contain the exact literal string "$fixtureSentinel"; the trusted provider
        substitutes a fresh unpredictable value each generation. Consumer HTTP assertions must observe all
        values and actual guarded SDK dispatch with exact arguments/counts; static fake results fail.
        Bounds: one provider profile, 1–8 calls/operations, 1–8 expected calls each (32 total), JSON response up to
        32 KiB/4096 nodes/depth16/256 array elements/128 object fields, profile file128KiB, checks64KiB,
        canonical manifest/schema/argument bounds. No caller URLs/headers.
        Unknown fixtures/dependencies/exports remain unsupported/Partial/Blocked; no arbitrary fixture loaders,
        host execution, internet/restore/hooks/analyzers or installed package mounts. Keep the six-generation
        lifecycle check. Fixture success is not installation, activation, native process proof or UI/E2E proof.
        """ + "\n" + SharedLibraryGuide;
}
