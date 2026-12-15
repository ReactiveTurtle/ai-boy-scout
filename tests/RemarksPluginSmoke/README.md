# Remarks plugin checks

## Comment-owned metadata (ITR-026)

The original author's name/time are directly above the full body in a single
aligned content block. The original file/line/code context is above it; status
tags belong to the original comment footer on the left, never the whole card.
Unknown local authors remain explicitly unknown. GitLab's existing source status
now presents the source-owned AI relevance, independent of both closure flags.
No projection/host API or identity storage is added.

Repeat from the repository root with a NEW output and your own SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/RemarksPluginSmoke/verify-comment-metadata.ps1 -Output artifacts/remark-metadata-repeat-own-id'
```

This runs relevance/model/discovery/public-contract regressions plus actual
consumer/local-source UI in visible maximized Chrome, including wide/narrow/125%,
long/unknown/unsafe-looking author names, exact code/text and draft/retry retention.
Add `-Native -BaseCatalog <clean-prepared-catalog> -GitChangesPackage <clean-package>`
to prepare Remarks/GitLab independently into that output and run the actual private
host/Git/HTTP/SQLite unified browser workflow. Those operations build owned fixtures;
they do not install packages or contact a live paid model. The caller must select
compatible existing packages, not installed directories containing durable data.

After an explicit standard package update, `installed.mjs` also asserts actual
author/file placement and left-side metadata without editing production comments,
settings or profiles. It preserves the original content and source-owned panels;
all production write/reply/analysis/closure actions remain untested by that read-only
scenario. The output must be absent before each run.

ITR-027: `installed.mjs --concept-followup` additionally checks the compact code
toolbar with always-visible selection guidance and the actual source-owned review
button's existing primary style/unchanged disabled predicate, without clicking it
or changing source state. Generic Chrome retains exact full/range copy and the
wide/narrow/125% checks. This is the human-approved follow-up to the one concept,
not a new generation or a claim of paid-model/write-action coverage.

Saved installed replay (from `D:\Projects\boy-scout`; new output each time):
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/RemarksPluginSmoke/verify-installed-concept.ps1`.
An agent must pass its own stable `-SessionId`; the manual default is unique.

Status: test sources prepared; **not run** by the implementation subagent, as requested.
No package was installed or deployed. Parent owns execution/real-source integration.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/RemarksPluginSmoke/model-test.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/RemarksPluginSmoke/discovery-test.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/RemarksPluginSmoke/browser.mjs artifacts/remarks-plugin-check'
```

The browser scenario builds only the explicitly selected UI package and synthetic
UI-only source fixtures into its own output. It starts a loopback HTTP catalog/assets/
source-API fixture, loads the actual guarded JS modules, then opens **visible Google
Chrome**, maximized with `viewport: null`. The narrow check resizes the real window;
125% uses the root font-size preference, not a smaller artificial viewport. Set
`PLAYWRIGHT_MODULE` to the installed Playwright module if the standard local path differs.
The runner does not install dependencies or packages and does not contact real APIs.
Material Symbols uses the repository's local WOFF2 served by the fixture; every
visual measurement/screenshot waits for `document.fonts.load` and `document.fonts.ready`.
Copy checks use an asynchronous browser-only `navigator.clipboard.writeText` stub
and assert its `writtenText` array. No clipboard permission is requested and the
user's system clipboard is neither read nor written.
On scenario failure, the runner preserves the original exception and independently
captures `failure.png`, `failure-dom.json` (including open shadow DOM),
`failure-sources.json` (catalog/mount/connection/projection/scope state), and
`failure-errors.json` (page errors, browser console, failed requests and fixture HTTP
history). `failure-artifacts.json` records which captures succeeded or failed;
diagnostic or cleanup failures do not replace the original scenario exception.

Coverage prepared:

- lightweight candidate filtering, unknown/foreign/disabled no module import;
- independent source descriptions/imports/reads, source-owned visible model/edition;
- no writes on discovery/mount, explicit reply only to the source API;
- current GitLab-like snapshot shape without presentation and optional split panels;
- legacy discussion factory, local presentation, distinct external/local closure;
- source-owned textarea identity/drafts across filtering/date reorder/priority changes;
- stale read snapshot/time retention, independent neighbour recovery;
- disable cleanup/re-enable, paging, exact clipboard code/range including blank lines;
- safe literal code/long Russian comments/Markdown, wide/narrow/font-size125%;
- context/epoch changes, late reads and final unmount.

`model-test.mjs` exercises the public `.mjs` SDK directly without Angular and checks
the full bounded projection, rejection rather than truncation, scope, URL boundaries,
priority ties, ownership, duplicate refresh, release, late completion and counts.
Its DOM double is intentionally not claimed as browser or real provider proof.

Still required before declaring delivery ready:

1. Run checks and inspect generated PNGs (`remarks-wide*.png`, `remarks-narrow*.png`).
2. Integrate actual dynamically discovered migrated local source + existing remote
   source through the common host catalog, including real project disable/re-enable.
3. Exercise source-owned analysis/reply/accept/reject/history/relevance/permissions
   and durable draft restoration with the real providers. Synthetic fixtures do not
   prove these workflows.
4. Verify host dynamic tab/alias (`comments`) and optional `commentId` exact-key links.
5. Follow the final screenshot/ChatGPT concept cycle in the parent session, after a
   running interface exists. Installation remains separately authorized.

Parent cutover: old Angular remarks projection/connection must become thin public
SDK wrappers if still consumed by tests, or be removed with their obsolete consumers.
Do not retain two production implementations. This subagent intentionally does not
edit the host/Angular/other plugins or existing workflow tests.

## Actual local source compact chat (remarks-ui ITR-024)

`local-chat-browser.mjs` builds the real GitChanges local source and Remarks consumer
UI modules into an own output. The loopback public catalog/API responses are
controlled fixtures, not a database migration, native execution, or live model.
It exercises the real source controllers/templates, bounded message scrolling,
explicit author icons, separate execution messages, original note/code retention,
older messages, exact lost-ack/retry, composer identity during Pending/Answered,
newer drafts, failed read/recovery, wide/narrow/125%, and ResizeObserver cleanup.
Only one addressed Reply intent is admitted by the fixture (two identical HTTP
requests for exact recovery); no new acceptance or closure is permitted.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-id>' -Command 'node tests/RemarksPluginSmoke/local-chat-browser.mjs artifacts/remarks-ui/plugin-compact-chat-repeat-own-id'
```

Playwright defaults to the existing visible-Chrome installation at
`%LOCALAPPDATA%/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs`;
override with `PLAYWRIGHT_MODULE` if needed. Source screenshot names: `chat-wide.png`,
`chat-125.png`, `chat-narrow.png`; `result.json` explicitly marks `installed:false`
and `nativeModel:false`. Nothing is installed or activated by this command.
Existing consumer/model/discovery checks remain separate regression coverage.

## Original remark author (remarks-ui ITR-025)

The actual consumer browser scenario checks author/name/time inside the original
note-card, not just file metadata. Known source authors render literally; null,
empty/whitespace names say «Автор не указан», never an invented current-user name.
Long names and HTML-looking names are tested without clipping or execution on
wide/narrow/125%; exact original comment/code and existing source controls remain.
Screenshots: `remark-author-note-wide.png`, `remark-author-long-wide.png`,
`remark-author-long-narrow-125.png`, `remark-author-note-narrow-125.png`.
`local-chat-browser.mjs` also checks the actual local source's unknown-author fallback.
These are controlled HTTP/UI tests, not proof of new identity storage or installed
GitLab/API integration. No new API/schema/author permission is introduced.

The minimal composer follow-up also checks a one-row empty field, native multiline
growth up to8rem with internal scrolling, shrink after clearing, icon-only send
with an accessible name/keyboard focus, and a single composer row on wide/narrow/125%.
It retains the existing exact-retry/draft/Pending/Answered/Uncertain checks.

## Installed read-only acceptance (parent-owned execution)

Repeat the final minimal-composer check in visible maximized Chrome from the root:
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/RemarksPluginSmoke/verify-installed-minimal.ps1`.
The saved wrapper acquires the required verify lock and uses a new output folder
on every replay. Override `-Target`, `-Output`, or `-SessionId` when needed; an agent
must pass its own stable SessionId. The default target is the explicitly selected
installed worktree in `artifacts/plugin-discovery/installed-target-89b3.json`.

`installed.mjs` does **not** build, prepare fixtures, install, update, enable plugins,
write profiles, submit replies, or invoke AI. Use a **new, nonexistent** output folder.
The target JSON must contain the real registered `projectId` and exact `directory`.
An optional `url` must address that same worktree; other query/deep-link parameters
and its hash are preserved while checking the declared alias and canonical tab.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session-id>' -Command 'node tests/RemarksPluginSmoke/installed.mjs --target artifacts/gitlab-comments/installed/target.json --output artifacts/plugin-discovery/remarks-installed-<new-unique-id> --base http://127.0.0.1:5207 --playwright-module "C:/path/to/playwright/index.mjs"'
```

`--playwright-module` overrides `PLAYWRIGHT_MODULE`; otherwise the existing local
sidebar-concept Playwright installation above is used. Chrome is visible, initially
maximized with `viewport:null`; narrow checks resize the actual browser window.
The existing local Material Symbols face must load before screenshots. No external
fonts, real clipboard access, response replacement, fake source DOM, permissions,
or stored-data changes are permitted. API mutation requests are blocked and fail
acceptance. One structured read is admitted: POST to the exact selected project's
owner `line-sources`, with the exact selected directory and only validated evidence
fields. `CommentLineSources.ReadAsync` and the native HTTP/Git fixtures establish
that it reads only; POST is transport, not mutation. Foreign scopes/routes/fields,
AI, comment writes, profiles/settings and every other POST/PUT/PATCH/DELETE remain
blocked. `allowedEvidenceReads` records the addressed reads without body contents.
Run its bounded guard regression through invoke-verify:
`node tests/RemarksPluginSmoke/installed-read-policy-test.mjs`.

The checker preflights real project/worktree registration/readability, public catalog,
installed Remarks version versus its source manifest, title/alias, ownership, and
actual source contributions. It waits up to90 seconds for primary UI reads; an
unconfigured optional GitLab source or unavailable model is reported without
requiring AI readiness to read comments. A source read error is never counted as
successful empty data. Natural background polling is observed without pressing
source refresh/sync buttons; the result distinguishes source-data from catalog-only
refresh. Filters and the local toggle are view-only and restored. Source draft/profile
inputs are inspected for retention, never filled or changed.

For actual items it verifies the full original projection/code and full visible
plain/Markdown comment text, source-owned panels/actions, closure labels, typography,
overflow and clipping. Screenshots: `installed-top-wide.png`, `installed-card-wide.png`,
`installed-card-narrow.png`, `installed-card-narrow-125.png`, and
`installed-final-wide.png` after stable reads and restored choices. With no cards,
explicit empty screenshot names and `cardProof:false` replace card evidence.

`result.json` contains counts/metadata, **not raw comment bodies or draft values**.
Source errors or absent card proof produce PARTIAL/exit2 rather than a false PASS.
Failures preserve the original exception and save local screenshot, DOM/shadow DOM,
source/meta/URL/network/page-error diagnostics. These artifacts may contain actual
user content and are **not automatically sent anywhere**. The parent must inspect
selected PNGs before sharing. Production negative-capability/mutation workflows stay
covered by owned fixtures; this read-only script does not reproduce them on real data.

Pass `--minimal-composer` to additionally verify actual local source composers are
single-row, unframed and label-free with an accessible icon-only send button at
wide/narrow/125%. This opt-in keeps other independent installed checks compatible
with older explicitly installed source packages. It does not type into production
drafts or send a message. An addressed `commentId` target also saves
`installed-target-card-wide.png` for final visual review.

Status: script prepared only; no installed-host run by this subagent. It does not
perform the screenshot/concept generation cycle or authorize publication.
