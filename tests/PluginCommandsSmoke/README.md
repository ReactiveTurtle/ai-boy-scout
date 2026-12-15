# Controlled public plugin commands

Run from the repository root under the shared verification lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command '& ./tests/PluginCommandsSmoke/run.ps1'
```

The saved scenario builds an owned fixture DLL and uses the actual Plugins.Host/private
runtime and loopback HTTP. Output is a new `artifacts/tasks-plugin/commands-<UUID>/scenario`.
No installed packages, application data, Jira, real worktrees or model sessions are changed.

Checks:
- actual installed-caller SDK → declared target POST and host-only HTTP feature attribution;
- raw POST refusal by the host **before a deliberately permissive fixture handler**;
- default unsupported/root refusal; unchanged read-only invocation and discovery limits;
- requestSchema admission, required UUID, bounded/detached body and URI arguments;
- duplicate JSON keys, project override, unsupported permissions and undeclared operations;
- foreign ownership, caller/target disablement, missing effective dependency;
- real one-use/expired/body-digest admission, and disablement after the ticket was issued;
- stale exact declaration refused after target reload, before any private handler effect;
- fixture owner's exact RequestId receipt deduplication (not host durable idempotency);
- malformed/oversize/redirect/cancelled responses preserve unknown + original RequestId,
  no automatic retry, original receipt readable independently;
- explicit non-success owner HTTP status preserved, pre-dispatch cancellation has no effect;
- six collectible target **and** caller generations while retaining completed command tasks.

The test-only ticket construction uses explicit InternalsVisibleTo; production callers
cannot register tickets, set caller identity or obtain a generic HTTP invocation endpoint.
The fixture's recorded effect is a synthetic file, not execution of a user command. It is
not a crash-safety proof for any future owner's business journal or a standing-authority grant.
The new Tasks UI/Jira/research workflow, Chrome and native session/Job behavior are not tested.

Regression/author delivery:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command '& ./tests/PluginDiscoverySmoke/run.ps1; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkshopSmoke -c Release -- --discovery-tools }'
```

Workshop verification checks the **actually paginated pre-work/recovery** SDK/instructions,
retains old pinned guides/tool policy, and does not add a command tool. Its bounded SDK
double is not a substitute for this actual host HTTP fixture.

## Installed host (GET-only)

`installed-readonly.ps1 -Mode Before -OutputDirectory <new-dir>` captures API/UI HTTP
readiness and current plugin identities without writes. After the separately authorized
standard host update, run `-Mode After -OutputDirectory <another-new-dir> -BeforeSnapshot
<before-dir>/result.json -FixtureResult <exact-passing-command-scenario>/result.json`.
Run both through `invoke-verify.ps1` with the same own SessionId. After checks unchanged
plugin identity/version/ownership, live command limits and SHA-256 identity of the published
host/SDK to the runtime-tested fixture. It does **not** install a consumer or execute a command
in the user application; there is no installed Jira/research/Chrome claim.
