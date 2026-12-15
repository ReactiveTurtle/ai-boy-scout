# Repository/worktree regression fixture after owner cutover

`Program.cs` migrates an owned host SQLite database normally, freezes its legacy
review archive offline, then supplies only an assigned `IPluginImportSnapshots`
snapshot to the **direct** GitChanges service fixture. The fixture's review database
is explicitly under its unique `artifacts/repository-workspace/<id>` directory.
It never installs a package or reads actual application data.

Review HTTP assertions now address `/api/plugins/git-changes/projects/<id>/review`.
They retain immutable anchors, replay/conflict, paging, all-open capture, concurrent
runner leases, per-comment answers and durable CreatingChat/Awaiting reconciliation.
The fixture uses the owner's real endpoints/services/persistence, but **is not an
isolated DLL lifecycle/collection proof**. Actual host no-store/origin checks were
moved to `tests/PluginWorkflowSmoke/ParentCommentsChecks.cs`, which invokes the private
plugin pipeline. The legacy host endpoint is asserted to return 410 without redirect.

`ReviewNativeChecks.cs` resolves the actual SessionManagement `IReadOnlyChatRuns`
through module registration with controlled `IChatSessions`/`ISessionTransport`.
It keeps authenticated wire/instruction/deny-all/queued recovery assertions and
checks opt-in native failure interruption without new prompts or sessions.
`--review-wire-only` does not invoke a model or a real native service.

## Browser status

`browser.mjs` is a preserved historical script, **obsolete
for the extracted Remarks/plugin UI**: built-in `app-git-diff`, `.remarks` and tab
selectors no longer establish the supported consumer path. `--browser` fails
explicitly rather than silently skipping assertions or producing a false PASS.
Current consumer/extension coverage belongs to `tests/RemarksPluginSmoke` and
`tests/PluginWorkflowSmoke/extension-surfaces-browser.mjs`; those checks are separate,
not proof that every historical browser assertion has been reverified.
`diagnose-live.mjs` remains a read-only repository Diff diagnostic, not a Remarks
consumer/UI acceptance check.

## PluginWorkflow integration handoff

The affected `ParentCommentsChecks`, `LineRangeChecks`, `ReviewFileChecks` and
`FileContextChecks` now use the owner's HTTP paths/DTOs and its explicitly configured
fixture SQLite store for test-only inspection/phase seeding. No consumer assertion
queries retired host review tables. The test project references GitChanges only for
typed fixtures; it does not register the implementation in the real isolated host.

`Program.cs` accepts `--plugin-catalog <prepared-directory>` and copies that source
into its own unique output, leaving the prepared catalog unchanged. Preflight reads
bounded manifests as JSON data, checks distinct IDs and the five explicitly selected
fixture packages (`git-changes`, `remarks`, `gitlab-comments`, `git-commit`,
`git-worktrees`); it does not install/execute packages. Without the option the old
`artifacts/plugins-development` source and four-package minimum remain supported.
The normal explicit fixture host still owns actual package admission/startup.

After normal host DB migration/seed and before `app.StartAsync`, Program now freezes
**only that unique fixture DB** using the offline `LegacyRepositoryReviewMigration`,
then calls the actual configured internal `PluginImportSnapshotStore.AssignAsync`
through the approved friend assembly seam. The assignment uses the parsed fixture
owner ID, actual installation owner, global archive owner null, one operation UUID,
and `repository-review-v1` with the export's exact source/digest/JSON. Its canonical
root must equal the fixture DB parent's store. The host writes its own immutable
receipt; Program prints its path/operation and does not reassign on restart/reload.
There is no root fake `IPluginImportSnapshots` or runtime exporter registration.

`PluginLifecycleChecks.cs` now receives the original fixture configuration and the
original assignment receipt from Program. Both restarts preserve all five data-dir
settings, validate the same canonical snapshot root and unchanged descriptor/receipt
bytes, and retain controlled capture-only `IChatSessions`/`IReadOnlyChatRuns`. No
re-export/reassignment happens on restart. The existing disable/re-enable/new-page
assertions remain, with explicit checks that the imported review owner also restarted.

`line-relevance.mjs` now reads comment details from the owner's exact review route;
its shift/change/delete/split/duplicate/CRLF/blob/traversal assertions are unchanged.
`file-context-browser.mjs` observes the exact owner save URL for its fixture project
and permits POSTs only to that URL or the same project's read-only line-sources URL.
It retains the +20/full, canonical version, live draft/DOM, range save/reload reveal,
failure/retry/stale/late-response, line relevance and wide/narrow/125% assertions.
There is no legacy-route fallback, ignored failed response or disabled assertion.

Program now explicitly configures owned data directories and installs a cancellable
capture-only session barrier for non-real modes because private review workers start
independently of removed root hosted services. Real-model modes are unchanged and
were not run. Execution/recovery proof belongs to the direct-owner and real
SessionManagement-wire regressions, not this capture-only barrier.

## Integrator commands (not executed by this subagent)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session>' -Command 'dotnet run --project tests/RepositoryWorkspaceSmoke -- --review-wire-only'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session>' -Command 'dotnet run --project tests/RepositoryWorkspaceSmoke'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --comment-review-only --plugin-catalog "artifacts/plugin-discovery/packages-a7e4-<UUID>"'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --extension-surfaces-only --plugin-catalog "artifacts/plugin-discovery/packages-a7e4-<UUID>"'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --review-file-only --plugin-catalog "artifacts/plugin-discovery/packages-a7e4-<UUID>"'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --file-context-only --browser --plugin-catalog "artifacts/plugin-discovery/packages-a7e4-<UUID>"'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --plugin-catalog "artifacts/plugin-discovery/packages-a7e4-<UUID>"'
```

The final command runs the default native-Git/HTTP path and both lifecycle restarts;
targeted `--review-file-only`/`--file-context-only` paths return before lifecycle.
The `--browser` command launches visible maximized Google Chrome. Current host UI,
dependencies and fresh selected packages are prepared by the parent before these
commands. This subagent did not run builds, tests, browser checks or deployment;
source adaptation is complete, runtime PASS is not claimed.

`--native-live` and `--inspect-native` are explicit diagnostic paths, never part of
the default run. The former may make paid model calls and requires separate approval.
