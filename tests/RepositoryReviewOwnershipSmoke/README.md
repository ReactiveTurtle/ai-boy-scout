# Repository review ownership fixture

Run from the repository root, only when verification is authorized:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'dotnet run --project tests/RepositoryReviewOwnershipSmoke/RepositoryReviewOwnershipSmoke.csproj'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'node tests/RepositoryReviewOwnershipSmoke/source-ui-contract.mjs'
```

Uses exclusively new `artifacts/repository-review-ownership/<UUID>` databases/repository.
No installed package or production database is opened/updated. Keeps evidence for inspection.

Freezes fixture SQLite into an assigned `repository-review-v1` JSON **before** the owner
host starts. Runtime receives only caller-bound `IPluginImportSnapshots`; no database
export service is registered or linked. This fixture constructs its own test snapshot;
the production offline exporter/updater freeze and assignment are separate infra tests.

Exercises actual SQLite import, digest, every ID/phase/revision, original
patch/reply/chat address, receipts, deleted-row sequence high-water marks, rollback,
restart through Describe metadata only without another payload read/reimport, explicit
missing-assignment failure versus an explicitly assigned empty archive,
descriptor/payload source/digest/byte-count mismatch,
generic configured host data-root isolation, explicit queue ticks, no second input for historical Awaiting,
no new chat for CreatingChat, unknown phase fences, HTTP legacy retirement and
disabled/missing-source no-fallback, and real Git HEAD/index/worktree preservation.

Session protocol is a controlled **public** `IChatSessions`/`IReadOnlyChatRuns` seam.
The guard regression resolves the real exported registration/contract before startup
and asserts no data directory, SQLite or import access. After startup it uses the real
owner action journal and guard, with a controlled public assignment capture seam:
valid acceptance passes, forged human text and a real temporary Git-file change fail.
The temporary change is restored in `finally`; no executor is run by this capture seam.
It asserts the review opts into `InterruptOnFailure`; native awaited interruption and
256/128 historical model/variant limits belong to SessionManagement's own tests.
The fixture does not prove native provider protocol, isolated ALC collection, actual host
catalog guards or Chrome. It mounts the real plugin endpoints behind a fixture guard;
run `CommentReviewWorkflowSmoke` with the newly prepared git-changes package **and a
fixture-owned initial snapshot assignment through the new infra seam** for the
actual isolated host/executor reply/reject/accept flows, and the parent discovery suite
for controlled public reads and source availability. UI/browser/production rollout must
be verified separately. No test is claimed to have passed merely because it exists.
Earlier PASS evidence predates the assigned-snapshot adaptation and is preliminary only;
the parent session must rerun the integrated checks. No further checks were run here.

The source UI contract fixture bundles the real local source with bounded Lit/DOM doubles.
It checks the exact projection, source-owned split panels, no write/AI on mount, original
pending/draft keys, exact explicit replay, preservation of later drafts, background read
failure/time and late-scope fences. It does not replace a visible Chrome scenario.
