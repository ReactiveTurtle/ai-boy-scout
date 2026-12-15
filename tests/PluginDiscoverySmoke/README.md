# Plugin discovery backend smoke

Parent session runs under the shared verification lock (this task does not install packages):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginDiscoverySmoke/run.ps1'
```

Uses owned temporary package directories, real collectible isolated DLLs and a real loopback
ASP.NET listener. Checks old/malformed/null/duplicate/unsafe manifests, list/detail and stable
IDs independent of display name, project ownership, origin/no-store, disabled dependencies,
declared GET binding, explicit non-success responses, contract/read-only/permissions refusal,
URL/header arguments, cancellation and response bounds, caller-bound private SDK imports
without mandatory target dependencies (one disabled source leaves another readable),
and six collections with data-only API metadata changes reflected after reload.
Also checks lightweight distinct contribution slots, bounded declarative tab aliases,
catalog-wide conflict refusal before DLL execution, priority/ordinal-key ordering, alias
projection in both discovery/detail and `/api/plugins`, and alias-content equality through
the six reloads and the PowerShell host/scoped update classifier.

No production writes, deployment, activation, native process checks or browser/UI proof.
Schema support is a bounded descriptive subset plus primitive URI type binding, not full JSON
Schema validation. New UI slots need the companion UI implementation; this backend test
only checks discovery and title validation. `preservation.mjs` belongs to the parent session.

## Installed local review preservation (parent-run, read-only)

These scripts do not deploy, migrate, install, enable, resolve, submit prompts or write
application data. They write only new evidence directories. Do not run them against a
different database/origin by inference; the parent controls the rollout and cutover.

Before the controlled stop, capture a **fresh** extended inventory:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session-id>' -Command 'node tests/PluginDiscoverySmoke/legacy-inventory.mjs artifacts/plugin-discovery/legacy-before-<new-id>'
```

The existing single positional output argument and `TODO_GRAPH_DB` / LOCALAPPDATA
legacy path selection are unchanged. SQLite is opened read-only with query-only and
one read transaction over fixed historical tables/column names. Existing `inventory`,
`jobPhases`, `replyPhases`, `capturedAt`, `databasePath` and flags are retained; small
SQLite integer representations preserve the earlier table-digest format. New
`sourceCaptureStartedAt` / `sourceCapturedAt` describe the capture window and
`isCutoverFence:false` is explicit: this is **not** the updater's later frozen snapshot.

`publicEvidence` retains per-project/stored-scope directory summaries, each historical
comment/request/item/job/decision ID and sequence/revision metadata, exact UTF-8 digests
of text/quote/patch/reply/error/request/context, semantic target/public DTO digests,
historical reply chat UUIDs, and ordered job-receipt comment IDs. No raw comment, quote,
patch, reply, error, request JSON or context JSON is exported. Paths/UUIDs/phase names
are addressing metadata. Unknown/malformed source projections set `ready:false` and
exit nonzero, rather than creating a misleading partial comparison baseline.

After the parent-controlled updater assigns/imports the actual frozen archive and the
new owner is available, compare only through its published GET API:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session-id>' -Command 'node tests/PluginDiscoverySmoke/installed-preservation.mjs artifacts/plugin-discovery/legacy-before-<id>/inventory.json artifacts/plugin-discovery/installed-preservation-<new-id> http://127.0.0.1:5207'
```

Arguments: `<before-inventory.json> <new-output-directory> [base-url]`. Base defaults to
`http://127.0.0.1:5207`; only loopback HTTP(S) origins without credentials/query/fragment
are accepted. Output must not already exist. Public GETs have a 30-second timeout,
16 MiB response bound and 10,000-page safety bound; limits fail explicitly, never truncate
or claim an empty result. Redirects are refused. There is no private owner DB, import
assignment file or legacy DB fallback in the post-check.

The checker paginates each historical project/directory scope and per-comment reply
history, reads saved comment/patch details, and reads each archived job request receipt.
It compares the actual DTO projection, normalizing UUID case, nullable range endpoints,
sorted JSON keys and all seven DateTimeOffset fractional digits to UTC ticks. Original
raw-row/TargetJson digests remain separate; semantic JSON comparison does not rewrite
the archive. Registered historical chat UUIDs and original reply sequences are compared;
private native-provider IDs/registry mappings are not read or inferred.

`preservation.json` contains coverage, per-scope failures, field-level digest/metadata
differences, GET status summaries and API-addressable `uiTargets` (project/directory/
comment/path). It exports no raw body/error text. A candidate does not prove the worktree
directory's current existence/native lifetime; browser verification remains separate.

Exit codes: **0** all archived *publicly comparable* fields match; **2** differences
(including legitimate intervening closed-state/revision/new-record changes); **1**
incomplete/unavailable/malformed reads or invalid baseline. A missing/disabled/stale
scope or missing archived ID is never an empty success. The baseline is not a cutover
fence, so differences require comparison with the controlled freeze, not automatic
data-loss attribution, overwrite or repair.

Specific remaining coverage gaps are recorded in the report: internal comment
sequence/request payload fields; decision receipt/history rows (no read-only GET);
internal reply item ID/context/comment revision; historical job model/variant/status/
leases and exact global private table counts. Current resolved/revision, every public
reply and every public job receipt are checked. Full import JSON equality belongs to
the dedicated import fixture/updater evidence, not a private-storage read bypass here.

These scripts have been saved for parent verification; their existence is not a PASS
or authorization to continue rollout past a failed lifecycle/collection preflight.

## Project/worktree/selected-file contribution SDK (ITR-007)

From the repository root, using the session verification lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginDiscoverySmoke/contribution-scope.mjs; if ($LASTEXITCODE -eq 0) { node tests/RemarksPluginSmoke/discovery-test.mjs }; if ($LASTEXITCODE -eq 0) { node tests/PluginDiscoverySmoke/contribution-scope-browser.mjs }'
```

`contribution-scope.mjs` uses a DOM double: catalog-driven scopes, legacy fail-closed,
bounded detached context, required fields, disable/retry, selected version/path/comparison
lifetime, late native-import fencing and final dispose. File context always needs directory.
`contribution-scope-browser.mjs` uses actual visible Google Chrome, start-maximized and
viewport:null with a private Node HTTP fixture serving the **actual source SDK** and owned
synthetic ESM contributions. It checks project scope without fake directory, independent
readiness, unchanged DOM/draft on a failed/background catalogue read, real delayed native
module import, file/version switch, disable/retry/inactive and final unmount. It never writes
to the installed application or installs/activates any package. The fixture is NOT evidence
of completed repository-list migration, background snapshots or production backend guards.

Browser default Playwright is the available local installation
`%LOCALAPPDATA%/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs`.
Override via PLAYWRIGHT_MODULE if it moves; CONTRIBUTION_SCOPE_OUTPUT sets a new evidence
directory (otherwise a unique `artifacts/worktree-loading/sdk-scope-<UUID>` is used).

Supported author alias compilation and actual pre-work/recovery SDK delivery:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/ui-sdk-boundary.mjs; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkshopSmoke -- --discovery-tools }'
```

The SDK is bundled per consumer package: a source change does not update installed plugin JS.
Host UI deployment must not be used as a workaround for the supported package lifecycle.
