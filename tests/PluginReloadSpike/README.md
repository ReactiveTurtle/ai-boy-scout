# Isolated in-process plugin generation experiment

Test-only host and two versions of the same `ITodoGraphPlugin` DLL. Does not alter
`AppHost`, `PluginCatalog`, installed packages, deployment queues, or SDK contracts.
No test plugin is installed or activated in the user's TodoGraph.

Run from the repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginReloadSpike/run.ps1'
```

The script builds two fixture versions and runs a real HTTP listener on an ephemeral
loopback port under one build/test lock. Results remain in a unique
`artifacts/plugin-reload-spike/<id>/result.json`.

## Evidence

- Actual DLL version 1.0.0.0 -> 1.1.0.0 in one process, same HTTP core identity.
- Independent DI scopes, singleton replacement/disposal, explicit host bridge.
- HTTP and host-to-plugin callbacks lease the old generation until scope disposal.
- Missing package is rejected without affecting the old generation.
- Busy calls defer reload without stopping workers or losing their generation.
- Worker stop timeout blocks publication, even if `BackgroundService.StopAsync`
  returns: `ExecuteTask` must actually complete. No second worker starts.
- Requests to the affected slot receive 503 during stop; core and another plugin
  continue using their original identity.
- Retry after worker completion replaces old routes and starts the new worker.
- Durable test intent is preserved. Old route is 404, new route is 200.
- Collectible context GC is measured and reported separately; a loader's unload
  request is not proof that ASP.NET/DI released every reference.

## Deliberate limits

This is not a safe updater or production reload endpoint. No dependency/ownership/
disabled enforcement, manifest verification, atomic package transaction, FIFO queues,
AInbox workflow, UI contribution reload, native DLLs, arbitrary host-service bridging,
or automatic rollback. Fixture capability results contain shared-contract data, not
plugin instances; callbacks do not escape their leases. Existing production consumers
of `IPluginAssignmentGuard`, `IDevelopmentChatFeature`, launch providers/processes
must be addressed explicitly before adopting this lifecycle. Workers that spawn
untracked tasks cannot be proven stopped by this experiment.

Uses the existing McMaster.NETCore.Plugins 2.0.0 and built-in ASP.NET routing/DI;
no new third-party library. File-watcher `EnableHotReload` is intentionally disabled.

## Diagnose and require actual code collection

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginReloadSpike/diagnose-unload.ps1; if ($LASTEXITCODE -eq 0) { powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginReloadSpike/run.ps1 -RequireUnload }'
```

Diagnosis compares DI/workers without routes, original implicit minimal-API service
binding, explicit `[FromServices]` with unchanged plugin-owned DTO, and explicit
binding plus plugin-owned System.Text.Json generated metadata. It reads existing
framework cache keys for root evidence; it never clears or mutates private caches.
`unload-diagnosis.json` preserves every result, including failures.

`-RequireUnload` uses the candidate explicit-binding/generated-JSON variant and
**fails** if the original generation survives, or if any of six retired contexts
survives repeated HTTP replacements. The DTO and service types remain inside each
plugin DLL. JSON generation is the standard .NET SDK generator, not a new package
or a custom serializer. The original implicit baseline remains reproducible using
the command above without `-RequireUnload`.

Runtime PASS is recorded in `.agent-work/tasks/plugin-scoped-deployment/ITR-004-release-collectible-generation.md`:
diagnostic controls distinguish both static roots, and all six retired contexts
are collected in the repeated real-HTTP test. These fixture checks do not migrate existing plugins or extend the workshop verifier to support
source generators. Its current bounded compiler constraints still apply.
