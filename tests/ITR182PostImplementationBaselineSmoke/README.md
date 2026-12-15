# Post-implementation baseline checkpoint

This smoke exercises the current template and a versioned update from the frozen
catalog revision 13 in `tests/Fixtures/default-development-revision-13.md`.
The fixture also pins ITR152/ITR163/ITR177 to their historical policies; their live
`--apply` mode is disabled because those policies were superseded.

Run from the repository root, through the shared verification lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet run --project tests/ITR182PostImplementationBaselineSmoke'
```

The smoke uses an isolated HTTP server and temporary SQLite database. It checks
all 32 layer subsets, immediate local-commit stages, one shared synchronization,
compatibility routing, waits/approval gates, selective corrections and UI fixes,
MR-event recovery, persistence, catalog revision conflicts and idempotence.
Decisions are scripted: it does not perform a real Git rebase or benchmark an LLM.

Live catalog update is explicit (`--capture`, then `--apply` through the same
verification wrapper). Capture retains a rollback/audit snapshot under the
project's `artifacts/itr182/catalog-before.json`; it must not overwrite an existing
backup. Apply checks the captured source/current revision, rejects unreviewed
customized instructions, verifies candidate and saved routes, and preserves
retained stage IDs/profiles, unrelated rules and active/historical run snapshots.
Normal regression execution does not need the live service or an ignored backup.
