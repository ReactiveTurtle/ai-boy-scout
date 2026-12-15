# Durable launch attempt journal

Internal backend proof, **not** a provider-runtime/UI launch test.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet run --project tests/LaunchAttemptJournalSmoke; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TodoGraphMigrationDriftSmoke }'
```

Uses only its own migrated SQLite files and project folders under
`artifacts/launch-attempt-journal/<unique-id>/`. No plugin installation, real application
launch, production binding changes, network service or process termination is performed.
The second .NET process writes a durable pre-callback marker then exits without running
an executor; its parent verifies recovery from the actual process boundary.

Coverage: existing-data upgrade, unique active-owner constraint (also bypassing store
validation), concurrent reserve/dispatch CAS, exact tenant/revision/runtime fences,
immutable saved-service/composition/preset context, per-service dispatch/handle receipts,
known cleanup vs uncertain callback, partial success, binding/archive/main guards,
corrupt/offline storage, reopening and actual owner-process exit. Closed attempts remain
history. An unknown attempt is not released by ordinary cleanup or another Start.

Not covered/implemented here: runtime registry bridge, native managed handles, provider
availability, permission workflow/AInbox responses, UI selector or real ServiceManagement.
The journal is not an admission permission token: runtime must additionally recheck current
profile/worktree/preset/permission and use guarded host dispatch; it must not retry a failed
commit as if no callback could have run. The current public launcher does not use this store.

## Installed read-only schema check

After the standard full update (not a package installation), from the repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<unique-session-id>' -Command 'dotnet run --project tests/LaunchAttemptJournalSmoke -- --installed-schema artifacts/launch-attempt-journal/installed-check'
```

This wrapper only holds lifecycle → build/test locks. The check opens SQLite with
`Mode=ReadOnly`, reads schema/migration metadata and row count, and compares installed
API/Infrastructure DLL hashes with the Release build. Database resolution follows AppHost:
`TODO_GRAPH_DB`, otherwise `%LOCALAPPDATA%/todo-graph-v2/todo-graph.db`. It never invokes
migrations, repairs rows, reserves production attempts, starts applications or changes
plugin settings. If the host has a different environment, use its verified database path;
do not silently check or create another database. JSON evidence includes the resolved path.

Existing `tests/LaunchProviderDispatchSmoke/installed.mjs --capture/--check <evidence>`
can independently compare public launch/profile/panel/plugin state across the update under
the same locks. That script also runs the existing visible Chrome read-only settings check;
its screenshots do not prove new runtime functionality.

If that strict comparison catches an **independently verified** concurrent package update,
retain its failed log and original before/after files. The optional evidence analyser below
allows exactly one named existing package's old→new version in the global and per-project
catalog metadata. Every other byte of parsed state must still compare equal; it does not
ignore settings, package ownership, reasons, profiles, panels or task statuses. It does not
make the original strict check pass or assert current network state. Do not use this to
explain an unknown change or replace the latest live read-only check.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'node tests/LaunchAttemptJournalSmoke/installed-state.mjs <evidence-directory> --expected-package-update <package-id> <verified-old-version> <verified-new-version>'
```
