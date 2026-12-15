# Explicit offline import snapshots

Run from the repository root, **only in the parent's verification session**:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginImportSnapshotsSmoke/run.ps1'
```

The runner builds its own private fixture and AppHost, then uses only fresh
`artifacts/plugin-import-snapshots/<UUID>` / `artifacts/plugin-import-updater-contract/<UUID>`
directories. No production app stop, package installation, database mutation or deployment.
The full updater script is never invoked by this test; its extracted import branch
runs with a fake CLI and owned admission/marker fixtures.

Coverage: actual read-only historical SQLite export (all four tables + sequences),
immutable atomic publication and exact operation replay, source/owner/caller identity,
missing/partial/tampered/oversized data, traversal and nested reparse rejection,
configured DB parent junction, real private startup before Running, retained shared
snapshot record + six collectible generations, actual early CLI subprocess with
fixture-only held standard locks and short-lived addressed admission. CLI denial
without admission/arbitrary DB selection and no provider/module bootstrap.

The positive CLI scenario checks port 5207 is free, just like the production command.
If the real application is listening, that scenario must be reported **blocked**;
do not stop it to run this suite. The rest of the snapshot/runtime tests do not use it.

SDK root registrations intentionally expose no ambient `IPluginImportSnapshots`.
Generic catalog integration calls `services.AddConfiguredPluginImportSnapshots()`
(namespace `TodoGraph.Plugins.Host`); the module supplies
`configuration["Plugins:ImportSnapshotsDirectory"] ??= Path.Combine(dataRoot, "plugin-imports")`.
If no explicit snapshot root exists, the already configured generic `Plugins:DataDirectory`
supplies its sibling `plugin-imports`; missing configuration fails instead of reading user data.
Standalone trusted fixtures can call `services.AddPluginImportSnapshots(databasePath)`
with their actual DB address. Runtime plugins
receive the caller-bound interface automatically through the private import allowlist.
Trusted fixtures may construct internal `PluginImportSnapshotStore` and use
`AssignAsync(recipient, actualOwner, sourceOwner, operationUuid, snapshot, token)`;
this is not an SDK or runtime grant API.

Not proof of the installed package's semantic migration/worker recovery: the owning
plugin has to independently validate and transactionally import its archive. No
browser/UI changes are part of this platform slice.
