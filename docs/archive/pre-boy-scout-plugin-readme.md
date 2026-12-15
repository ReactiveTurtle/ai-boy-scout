# Исторический README до завершения переноса Boy Scout

> Исторический снимок, сохранённый без удаления прежней документации TodoGraph.
> Отдельное приложение Boy Scout, его UI/API/CLI worker и старые команды ниже
> удалены. Для действующих команд используйте корневой README и README плагина.

TodoGraph работает на `http://127.0.0.1:5207`. Boy Scout переносится из отдельного
приложения в самостоятельный optional-плагин `boy-scout` (`isolated-v1`): отчёты,
история, проектные API/UI и фоновая read-only ИИ-проверка находятся в пакете владельца.
Сессиями управляет SessionManagement; отдельного CLI-worker нет. MCP — тонкий
HTTP-клиент плагина, не владелец SQLite. Новых Firebase/BST-задач плагин не создаёт.

Контракт, лимиты, подготовка пакета и перенос старой базы:
[`src/Plugins/BoyScout/README.md`](src/Plugins/BoyScout/README.md).
Проверки и точная повторяемая команда:
[`tests/BoyScoutPluginSmoke/README.md`](tests/BoyScoutPluginSmoke/README.md).
Состояние фактического cutover/установки (не выводить его из наличия source):
[задача переноса](.agent-work/tasks/boy-scout-plugin/index.md).

Исходная `%LOCALAPPDATA%\boy-scout-mcp\reports.db` сохраняется для восстановления;
импорт проверяет исходные BSR IDs, тексты, даты, статусы и историю. Работающие данные
плагина хранятся отдельно от кода в `<Plugins:DataDirectory>/boy-scout`.

## TodoGraph microservice

The independent task analyst uses one cumulative task-linked analysis: a host-owned queue feeds bounded, deny-all evidence packets, saves each conclusion with immutable snapshot/source/projection references, and synthesizes **all** conclusions. New text analyses use v3 typed records: JSON-in-string is decoded and exact blocks are shared across files while preserving every occurrence/source identity. Review packets contain up to 96k characters; aliases wait for canonical Review and receive bounded saved interpretation context rather than bare hashes. Fresh large-packet calls require an authenticated model-limit preflight and conservative OpenAI byte-level text-token bound; unknown limits fail closed. Image requests keep the supported v2 path. Prepared work is measured before dispatch; volume and rolling approximate ETA are not raw-file/image coverage or model-quality proof. The cycle remains 100 packets or 30 minutes, followed by a manual resumable pause. Existing v1/v2 offsets/caps are never silently changed: explicit optimization of a paused older analysis creates one successor on the SAME snapshot, preserving **every** prior note as historical data with new coverage. Historical reports remain immutable, and viewing/updating the app never starts a successor. Commands, version/budget/ETA limitations and operational checks: [Task analyst smoke](tests/TaskAnalystSmoke/README.md).

Task evidence, read-only session/document APIs and automatic background archival after a configurable delay from completion are documented in [Task materials API](docs/task-materials-api.md). Settings → Материалы задач controls the delay; original sessions are retained until the saved copy is verified.

TodoGraph runs on `http://127.0.0.1:5207`; start it with `npm run start:todo-graph`. It is a module whose layers are `TodoGraph.Domain`, `TodoGraph.Application` (CQRS), `TodoGraph.Infrastructure` (EF Core SQLite), and `TodoGraph.Api` (minimal endpoints and SignalR, compiled as `TodoGraph.Module`), with an Angular WebApp. The external `src/AppHost` composes it with independent **SessionManagement** and **Inbox** modules through `ModuleContracts`; modules do not reference peer implementations. The published executable retains its `TodoGraph.Api.dll` name. Boundaries and architecture-test commands are documented in [`src/Modules/README.md`](src/Modules/README.md). The API supports Projects/ProjectTasks, global Process catalog editing (`/api/processes`), and persisted sequential ProcessRuns. Processes contain ordered Blocks and Stages; stages may have bounded backward links within their block. The OpenCode worker sends each Stage's instructions to the LLM, which uses the selected project's skills and tools. Project creation broadcasts `ProjectCreated` on `/hubs/projects`. Set `TODO_GRAPH_DB` to override the database path; the default is `%LOCALAPPDATA%\todo-graph-v2\todo-graph.db`.

Stages have no Git/GitLab executors: worktree creation, review checks and local commits are instructions implemented by LLM project skills. This repository supplies `.opencode/skills/create-task-worktree` and `.opencode/skills/gitlab-task-review`; other selected projects need their own applicable skills/tools. The standard development scenario is initial template data in `src/TodoGraph.Infrastructure/Persistence/Templates/default-development.json`, editable through the same UI as other processes. Startup converts old built-in roles once, then preserves edits; existing task runs keep their immutable snapshots and use the explicit **Update Process** action to start the revised definition.

After a GitLab review-fix commit, **Отправка исправления и ответ разработчика в MR** waits until read-only checks confirm both the pushed fix and the developer's reply in the corresponding discussion. **Проверить отправку и ответ** requests a new check, not approval or proof. The agent does not push, reply, or resolve on the user's behalf; only verified evidence returns the process to review.

The latest standard template discusses the task against a recorded confirmed base before creating a task worktree. Main is the root of integration; in `main <- MR-A <- MR-B`, B uses A's confirmed branch/SHA and reviews only its own diff against A. `Baseline.md` records root/immediate-parent refs and SHAs plus the relevant MR chain's project/source/target/state evidence. An open parent permits child discussion and implementation. Two automatic critique rounds refine database-backed Markdown; chain-wide `fetch`/impact checks reopen discussion on material parent/root changes. The user reviews understanding/solution and a separate layer-change artifact on that verified base. A final freshness check precedes worktree and Domain → Application → Infrastructure → API → UI implementation; checks repeat before verification, MR and later review. On existing installations, use **Из стандартного шаблона** to create the latest editable definition without overwriting customized entries; configured default model/variant settings are inherited. Select it for a new task or use **Сменить процесс** for an existing task.

After its own review/merge, a task enters **Ожидание интеграции каскада**. Merging into an open parent does not finish the Process. **Перепроверить интеграцию** resumes the agent's check; it stays waiting while required dependencies remain unintegrated and finishes only after verified integration of the task's changes into main. `Integration.md` preserves evidence and report revisions. Squash/rebase merge requires checking actual integrated changes/merge SHA rather than relying only on original-tip ancestry. Changed targets, closed-without-merge parents, missing/inaccessible refs and cycles require clarification instead of silently choosing main. The process host does not poll GitLab or mutate MR targets; those operations remain project-skill/user responsibilities. The independent [gitlab-comments plugin](docs/gitlab-comments-plugin.md) polls explicitly subscribed MR discussions read-only without advancing processes. Its repository-toolbar dialog can manually launch a separate read-only AI review of one discussion and pinned MR Diff; local marks never launch it automatically.

The layer plan explicitly classifies Domain, Application, Infrastructure, API and UI, including dependent scenarios/checks and evidence for non-applicability. After worktree preparation, the agent selects the first affected layer; after each non-UI layer commit, it selects the next affected layer or general verification. Unaffected layers' implementation/rebase/commit stages are skipped entirely. UI still passes through its dedicated test stage when applicable. Missing applicability evidence requires clarification; newly affected layers return through `revise-plan` to plan agreement. These are configured agent-selected routes, not host interpretation of Markdown. Existing rebase/review return rules remain authoritative, and existing runs acquire new routes only through explicit process refresh.

The Stage result's nullable `gitLabMergeRequestUrl` explicitly patches **the current task's own** MR, after the agent verifies source/target ownership. Missing/null leaves existing metadata unchanged. Raw dialogue URLs no longer populate that field automatically: parent/dependency links belong in discussion/Baseline.md. Historical seven-field results remain readable. Every Stage work and result-formatting prompt includes authoritative latest Markdown IDs/content, including on continuation, so revisions use exact host-assigned artifact IDs. Documents such as Baseline.md are stored in TodoGraph's database; agents use the supplied editions instead of asking the user for internal IDs or filesystem paths.

The process editor supports a separate textual **Условие прохождения**, named allowed transitions, input fields (text/multiline/checkbox), and intent buttons. Transitions target a Stage in the same block, including backward/self links, or explicitly finish the Process. Successful transitions require a passed assessment; revision transitions require an unmet criterion. Configured stages return `decision: { "passed": true, "reason": "Observed evidence", "transitionId": "configured-id" }`; while asking a question, `transitionId` is null. Sequential criterion-bearing stages also use null and need `passed: true` to advance. Historical stages/results without these settings retain sequential/backward-link behavior.

Buttons submit intent and validated field values through `POST /api/projects/{projectId}/tasks/{taskId}/process-run/continue`; the agent still selects the configured route. Approval-gated success requires a real approval action for the current interaction and exact latest Markdown versions. Stale/double submissions cannot resume a newer interaction, and newly published revisions need new approval. Definitions, forms and routes are snapshotted for each run; decisions and their explanations appear in the task log. Stage behavior is configured through `PUT /api/processes/{processId}/blocks/{blockId}/stages/{stageId}/behavior`; `POST /api/processes/from-template` creates the latest standard template.

In **Процессы**, **Улучшить процесс с ИИ** opens a dedicated right-sidebar case with a change request, actual model/version context and its own submit action. It uses the configured process model/reasoning to revise the complete Markdown definition and automatically apply a new version of actual stages/routes. The dedicated authoring session has tools disabled and does not execute stage instructions. The separate **Параметры процесса** gear contains profile, direct **Редактировать Markdown процесса** and history controls; reserved `<!-- todograph:… -->` markers retain stable IDs, profiles and workflow metadata. The stage forms and text share one lossless definition. **Журнал версий и причин изменений** retains prior text and separate change explanations; restoring an edition applies it as a new version. Invalid/oversized text and stale revisions preserve UI drafts. The process-authored stage context (shared prompt + stage instructions + criterion + workflow, excluding task history and host protocol) has a tested 27 KiB UTF-8 budget. Keep actionable rules concise and incident stories in the journal.

The directed stage graph shows sequential transitions, named branches, self/backward routes and process completion. Drag nodes freely, use zoom/**Вместить**, or reset **Слева направо**; node positions do not change execution. Layout is saved in the current browser per process/stable stage ID. Click a node to open its stage settings; arrow keys move focused nodes. Text API: `PUT /api/processes/{id}/source` with `expectedRevision`, `sourceText`, `summary`; AI API: `POST /api/processes/{id}/author` with `expectedRevision`, `sourceText`, `instructions`; history: `GET /api/processes/{id}/versions` and `/versions/{revision}`. New definitions affect new runs; existing runs retain their snapshots until explicitly refreshed/switched.

The graph fills the entire routed workspace while keeping the application menu/header available. Hold the mouse on empty canvas to pan freely; the wheel zooms around the pointer without a modifier key. Node dragging changes only layout. Selecting a node or arrow opens its graph-local inspector for instructions, profiles, criteria, target/label/completion conditions and bounded repeats. **Добавить этап** creates a node; **+** on a source node followed by a target node prepares a new connection. Graph saves serialize through the same atomic Markdown/version endpoint, preserving stable IDs, current-run snapshots, budgets and conflict detection. Explicit routes remain block-local; block-to-block sequential advancement follows block order. Incoming configured links must be removed/retargeted before deleting their stage, and a stage retains at least one outgoing route.

**Компактно** arranges long definitions in folded rows; short orthogonal arrows can enter from any appropriate node side, including vertical transitions. **Слева направо** restores a single horizontal chain; both arrangements and manual placement persist in the browser. Select the Process in the toolbar and use its **Параметры процесса** gear to edit name, model/reasoning, prompt, Markdown and history without leaving the graph. The parameter footer commits the profile and all pending stage drafts atomically; AI improvement has its separate entry/form. Stage order is changed explicitly with **Этап раньше / Этап позже**, independently of visual position. Inspector header/footer stay visible during scrolling.

The **Вид** menu contains the compact/horizontal arrangements. Nodes support negative coordinates and free placement in every direction; **Вместить** uses actual node/path bounds. Connections are routed jointly with a lazy-loaded libavoid engine, separate pins and spaced parallel tracks; line weight remains visible during zoom. The bottom-left **Обозначения** toggle explains styles; there is no minimap. Each stage card shows its effective model/reasoning, including inheritance and draft changes, with the canonical ID in its tooltip. The designer's headings/actions and fixed inspector save footer use actual process data rather than example content. Initial loading uses the graph workspace instead of a zero-count catalog, and optional OpenCode model discovery does not block the graph; errors offer retry.

Camera movement is frame-coalesced and changes only the transform, without routing work. Rendering uses normalized local bounds while storage retains exact world coordinates. Native routing sessions, unaffected geometry and still-valid labels are reused; topology/port-order changes still trigger full-quality recalculation. SVG paths are not covered by background eraser strokes, and keyboard focus uses explicit line highlighting rather than an unrelated bounding rectangle.

Full global routing and measured explanation placement run in a dedicated Web Worker. While it calculates, elastic endpoint previews keep all connections visible and attached; only the latest pending pose is queued. Node/camera input is frame-coalesced, initial geometry stays behind the loader, and late replies cannot replace a newer pose/process. Transition descriptions display every original character in multiline SVG boxes, with a matching-color leader/anchor and joint hover/selection. Automatic compact/horizontal spacing budgets for full measured boxes and connection density; the initial layout waits for measured spacing to stabilize. Use **Вид → Компактно** or **Слева направо** to apply the new spacing to an existing saved arrangement. Explanations are kept near their route where space permits; explicitly dense manual positions retain an outside-lane fallback.

Text dimensions come from cached actual SVG glyphs in the document (regular and bold), including document-loaded fonts, rather than worker fallback fonts. Font loading/size changes refresh these dimensions. Each horizontal corridor reserves the summed widths of its own explanations; vertical corridors reserve their summed heights. Clearances include separate route tracks and text-box padding; other gaps are not expanded by an unrelated description (aligned grid columns share their column's maximum demand).

Requirements clarification returns the confirmed task name in `title`. When preparing a matching existing task worktree, the skill checks the verified immediate parent's commit: if absent, rebase the same child branch/worktree onto that parent. A rewritten or squash-integrated parent requires a proven old child boundary and appropriate child-only `--onto` rebase, preserving the task's own commits without replaying the parent. Dirty/conflicting/ambiguous states follow the project's safe-rebase checks; the decided action is not reopened as a choice between leaving the branch stale and creating another branch.

A Stage can complete with a `conclusion` without changing task metadata, pause with a concrete `userPrompt`, or use a configured backward link through `repeatReason`. After a skill creates/selects a directory, a successful Stage may return an absolute existing `workingDirectory`; subsequent Stage chats use it. Directory handoffs are persisted as artifacts and included in Inbox discovery and stop/abort handling. The host neither creates the directory nor infers it from Stage names. GitLab stage review is performed by the LLM skill; the process host does not poll GitLab or add implicit review/commit transitions. Optional plugin-local comments/marks do not replace this stage contract. Restart OpenCode after adding/changing project skills so they are discovered.

New Stage turns use two messages in the same chat: ordinary work first, then an automatic request to format its established outcome as the Stage JSON result. The host adds neither the result schema nor an announcement of later formatting to the work request. The formatting turn is instructed to use existing evidence and actual human decisions, without tools, repeated work or checks. Each execution/continuation has deterministic work/result message IDs; restart recovery resumes the missing phase rather than repeating work. Existing one-turn chats remain readable.

Stage waiting has no fixed total-duration limit while OpenCode reports `busy`/`retry` or has an outstanding human question/permission. The configured request timeout still protects HTTP calls and an idle session that never supplies a final result. For a normal Stage already blocked by a timeout, the worker reads the exact current execution/session/prompt result. A valid late result is applied through normal validation without creating a retry execution. After successful probes positively establish no result, active work or human request, the worker automatically continues remaining authorized work in the same chat/execution. If formatting was already requested, it requests only result JSON from existing evidence instead. A durable system log/sequence correlates that request; one automatic recovery per real continuation prevents endless prompt loops across reload/restart. A still-idle automatic recovery remains observable and permits manual recovery; a new actual user turn has its own recovery identity. Connection outages, real chat errors and invalid results do not initiate this automatic continuation. Stop/retry/switch and newer continuations invalidate old results. Malformed or semantically invalid formatting results remain blocked rather than being accepted as success or starting an unbounded repair loop.

After a timeout clears the transient pending response, recovery retains the current turn's durable log-sequence prompt identity. It must not read the already-consumed initial answer. The matching logged human comment is forwarded idempotently if its earlier transmission failed; document revisions still replace only the exact current edition in that run.

Stages may publish work results through `artifacts: [{ "name": "Report.md", "markdown": "# Result\n...", "replacesArtifactId": null }]`, including while asking for user review. TodoGraph renders the Markdown on task progress and lets users comment on each exact version. Select saved comments and use **Передать замечания в этап** while the Stage waits for a response; the LLM receives the selected comments and authoritative Markdown in the same Stage chat. Posting a comment alone does not resume execution. Revisions publish a new artifact with the latest prior ID in `replacesArtifactId`, preserving old content/comments. Existing Stage results without `artifacts` remain readable. The default template includes internal Markdown review before MR creation and the later GitLab review. Historical run artifacts/comments remain readable after Process refresh.

Task progress has separate **Текущий этап** and **Артефакты** tabs. The Stage panel shows actual status/timing/agent activity and the user decision; the artifact workspace shows **one current document edition at a time**. **Требования** contains accepted behavior/scenarios/scope, while **Инженерные решения** describes choices actually implemented in code, their reasons and verification. Tab switches preserve draft text and its exact target. Publishers declare `documentType: "Requirements" | "EngineeringDecisions" | "Supporting"`; main documents are updated through exact-version replacements, not fragmented into multiple current documents of one purpose. Baseline/layer plans/integration evidence are supporting material. Old untyped documents remain readable and may be explicitly assigned a main purpose while the run waits for review or is complete; assignment preserves content as a new edition and does not approve/resume work.

Markdown renders as source-aligned numbered rows, including headings, multiline emphasis, list continuations, links, table rows and code. Hover highlights a row; clicking its content opens/focuses the inline composer. The **+** appears only when hovering/focusing its line number; Shift-click extends the range. Links and text selection keep native behavior. Saved threads and agent responses appear directly below the reviewed line. A comment optionally includes `anchor: { "startLine": 3, "endLine": 5, "quotedText": "exact LF-normalized lines" }`; the server validates its 1-based inclusive range against the immutable target edition. Drafts remain bound to that edition if a newer one arrives. Prior-edition remarks retain their original quote in an explicitly labelled section and are never silently moved onto current text. Whole-document comments remain at document level. Rendering uses Angular HTML sanitization. Selected remarks carry the exact old range/content plus the current document to the agent. Engineering fixes return through development and update the same engineering document before review; acceptance proceeds toward MR.

The standard template explicitly selects a supported model/reasoning pair for every Stage: latest listed Sol 6.1 for all four discussion/layer-plan critique passes and code/Git/contract work, Terra 6.1 for planning/verification/root-cause passes, Luna 6 for Stage 1.1 (task, base branch and MR chain) and user-decision/MR-request passes. Nineteen Stages use high and seven medium reasoning. This is an initial allocation, not a pricing benchmark: the connected provider reports zero model costs and does not establish actual ChatGPT tariff/quota consumption. New runs capture these settings; existing runs retain immutable profiles.

Tasks are listed newest meaningful update first, including metadata, process progress and saved remarks; read-only polling and unchanged timers do not continually reorder the list. Journal entries put their snapshot Stage position/title and execution number directly after the entry name. Independent per-task workers prevent a long turn in one task from starving another task's chat creation.

For document UI verification, use `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/verify-document-review.ps1 -SessionId <unique-session> -Scenario lines` (focused default), or explicitly `-Scenario all` for the full review/rework/MR regression. The command holds the shared lock for build -> test. Browser phases/actions/process lifetime are bounded and diagnosed; the test rejects direct unguarded invocations.

After code remarks have final `Addressed`/`Rejected` decisions, an approval-gated engineering review shows their actual explanation and check evidence **inside the user decision panel**, then asks **Принимаете результат обработки замечаний?** with **Принять результат** / **Нужны доработки** actions. The summary derives from persisted decisions linked to engineering-document comments; planned work is not shown as a completed fix. Exact-version approval and configured transition semantics remain authoritative. Standard agent instructions also require an explicit resolution/check summary in `userPrompt`, rather than only report links/IDs.

Forwarded remarks are immutable `ReviewFeedback` artifacts containing the original comment IDs, editions and quotes. A non-approval intent button can also collect its form text as feedback on the latest main document using `feedbackDocumentType: "Requirements" | "EngineeringDecisions"`. Internal-review code corrections return to development and then repeat review. The agent publishes one evolving `ReviewResolution` artifact with `reviewResponses: [{ "commentId": "UUID", "outcome": "Planned|Addressed|Rejected|NeedsClarification", "explanation": "Decision and cause", "evidence": "Code/check evidence", "prevention": "How to avoid recurrence" }]`. Each response appears beside the original remark, including a forwarded remark on an older edition, with a link to **Разбор замечаний**. Only explicitly submitted IDs are accepted; revisions retain earlier responses. Planned fixes become actual decisions/evidence after development and return to review. A justified rejection cannot approve work or advance to MR. After proven integration into main, the final **Разбор замечаний и работа над ошибками** Stage records facts, proposed causes and bounded improvement proposals in `ProcessImprovements.md` (`Supporting`), using the full task history and separate processing/waiting times. It does not change the process or task code without a separate user assignment. The previous self-improvement coordinator, feedback API and owned history are removed without an archive; see [removal boundaries](docs/self-improvement-removal.md). Existing runs retain their process snapshots; host instructions explicitly retire only the old feedback-handoff requirement, not human approvals or other Stage gates.

On task progress, **Сменить процесс** selects another configured Process. The current run is stopped and preserved as history, and the selected Process starts at its first Stage. The target is validated before interrupting current work; an unconfirmed abort prevents replacement. Task requirements/images/metadata and old chats/artifacts/comments are preserved; the new run has fresh Stage execution state and directory assignment. Use **Обновить процесс** to refresh the existing definition instead. The API action is `POST /api/projects/{projectId}/tasks/{taskId}/process-run/switch` with `expectedRunId` and `processId`.

**Обновить процесс** uses AI to select a continuation Stage from the updated definition based on the old/new instructions and criteria, complete task history, documents, user answers and unresolved wait state. Exact Stage hashes are evidence, not a restart rule: changing a model or shared prompt does not by itself discard completed work. The old run is stopped before assessment and preserved as history. The replacement retains the task's worktree/directory and copies documents with new artifact IDs, edition links and provenance; existing review comment IDs/anchors remain available. The selected Stage receives current document IDs and cross-run history so it can revise existing results. The AI explanation is recorded as `ProcessRefreshed` in the chronology. Updating is not user approval or an answer to a pending question. A failed/invalid assessment or a concurrent run/definition/comment change prevents replacement instead of silently starting at the first Stage; retry **Обновить процесс** after resolving the error. The API action remains `POST /api/projects/{projectId}/tasks/{taskId}/process-run/refresh` with `expectedRunId`; it uses the updated Process's configured model/reasoning. If the old definition was removed, the current default is assessed as the target.

Process updating is a durable task-panel state, with persisted `Queued` / `Assessing` / `Completed` / `Interrupted` / `Failed` operations in `process_refresh_operations`. The refresh action queues host-owned work and returns promptly; normal task polling exposes `refresh` on the ProcessRun DTO. **Обновление процесса** on the main task panel shows **Открыть чат обновления процесса** as soon as the session is created, before the model answers. Navigation/reload does not cancel assessment or create another prompt. Connection loss, timeout or host interruption offers **Продолжить обновление**: `POST /api/projects/{projectId}/tasks/{taskId}/process-run/refresh/continue` with `expectedRunId` and `expectedRefreshId` requeues the SAME operation/session. The original input, correlated message ID and continuation count are persisted. A saved completed answer is consumed first; an active assessment is observed without resubmission. A missing request is delivered using its saved identity; a confirmed idle assessment receives a continuation in the same conversation without resending the full original assessment. Original process/run/comment evidence is revalidated before applying a result. Earlier interrupted operations recover their original request from the existing chat, and old refresh calls also resume a resumable operation. Terminal invalid/stale assessments retain their diagnosis and permit an explicit new attempt. Completion retains the chat link. Earlier successful refreshes expose their actual session from the immutable decision log, without inventing a start time.

Large refresh assessments do not send the entire accumulated history as one model prompt. Inputs over 48 KiB use a lossless projection (shared identical text and removal of exactly derived prompt copies), bounded evidence packets and isolated deny-all child chats. All source values, including old decisions and document versions, remain in persisted input and are delivered in the packets; there is no last-N-history cutoff. Evidence notes are synthesized in bounded groups before final Stage selection. Each request is guarded at 96 KiB UTF-8; notes are guarded at 16 KiB, with at most one size-only rewrite instead of text slicing. Notes are model interpretations, not new human approval. Deterministic child-session/message identities recover completed parts after reconnect/restart, and an explicit continuation can resume an idle incomplete part without resending its original evidence. Invalid/oversized notes or an invalid final Stage stop the assessment without creating a replacement run. The original persisted input, final Stage validation and stale-context guards are unchanged.

For a failed/interrupted assessment, **Продолжить обновление** reuses its operation/chat/ready parts. The separate **Начать оценку заново** action asks for confirmation and creates a fresh operation/chat with current task evidence; all parts are recomputed. The previous attempt, error, saved input and chat remain stored; task documents/history are not reset. API: `POST .../process-run/refresh/restart` requires `expectedRunId` and `expectedRefreshId`; stale/concurrent clicks, an active/completed assessment, a resumed run or an unchanged target are rejected without enqueueing another operation. Restart is available only while the current run is stopped/completed. After successful application, a durable **Процесс обновлён** status remains visible after reload alongside the chat link, without hiding current-Stage work/questions; a newer pending process version hides that old success notice. Starting fresh does not itself fix an OpenCode read timeout.

Each Stage execution shows its actual worker start, processing duration and a separate human-response wait duration. Questions returned by a Stage and OpenCode question/permission requests pause processing and accumulate waiting instead; overlapping requests count as one wait until all are resolved. Queued time is excluded. Counters survive page reloads, freeze on completion/stop/error, and remain attached to historical executions; retries start separate measurements. Historical executions without recorded timing show no invented start or duration.

Task progress also shows **Последняя активность агента**: the latest reasoning text exposed by OpenCode, assistant message and tool output from the current Stage chat. It refreshes with progress polling, clears prior-turn output when a new user turn starts, and shows explicit empty/unavailable states. Each preview is limited to its last 8,000 characters; the full chat remains linked until cleanup. This read-only preview uses `GET /api/projects/{projectId}/tasks/{taskId}/process-run/agent-activity` and does not change Stage execution or persist message contents.

After a task reaches `Completed`, background cleanup deletes its OpenCode Stage sessions, retries, superseded-run sessions, their descendants and legacy task-specific review chats. It also covers tasks completed before the service update. Each execution's original directory is respected. Successful deletion removes the saved chat link; task logs, execution timings, Markdown editions and comments remain in TodoGraph. Cleanup retries failures and resumes after service restart; running, waiting, blocked and stopped tasks retain their sessions. A process switch/refresh is serialized with cleanup. Completion still requires the configured final integration check; an intermediate MR merge or human wait does not trigger deletion.

On Windows, install dependencies once with `npm install --prefix src/TodoGraph.WebApp`, then install or update the local app with one command:

```powershell
npm.cmd run update:todo-graph
```

The command requests administrator rights, retires this installation's old `TodoGraph.OpenCode` watchdog, then replaces the API/UI and waits for HTTP readiness. The UI and API are served together at `http://127.0.0.1:5207`. TodoGraph uses the native shared **OpenCode v2** service, discovered and authenticated from `~/.local/state/opencode/service.json` (or `$XDG_STATE_HOME/opencode/service.json`); credentials are not copied into TodoGraph configuration. Updating or removing TodoGraph never starts, stops or restarts that shared service. `install:todo-graph-background` uses the same protected workflow. The database and API log (`logs\api.log`) remain under `%LOCALAPPDATA%\todo-graph-v2`.

Updates, startup-task removal and `npm.cmd run deploy:todo-graph-ui` (static UI only) share `artifacts/todograph-update.lock`. The update lock is held for the entire operation, including waiting for the existing build/test lock, publishing, restarting and readiness checks. Concurrent commands wait and report the owning session. Agent sessions must supply their own stable ID, for example `npm.cmd run update:todo-graph -- -SessionId local-update-a83f2`; manual commands generate a unique ID automatically. Run these commands directly: they acquire update → build/test locks themselves and reject invocation from inside `invoke-verify.ps1`. Do not remove lock files or publish directly over the running app.

Host publication and host static UI deployment preserve installed plugin files; neither rebuilds plugins. Prepare one bundled package with `scripts/publish-plugins.ps1 -PluginId <id> -Output <new-owned-output>` under `invoke-verify.ps1`, then use the supported [scoped updater](docs/plugin-local-maintenance.md) for an explicitly installed compatible `isolated-v1` package. Plugin JS is package code too, not part of host static deployment. Existing bundled global packages require the documented one-time exact-baseline registration; building a package never installs or activates it. Initial installation and incompatible contract changes remain explicit operations.

Both update and build/test locks have automatic, independent FIFO queues. Existing commands need no new flags: each invocation prints its request ID and queue position, then waits without a timeout. Position 1 is the next waiter; the active owner is reported separately. Position/owner changes are printed while waiting. An update joins the build/test queue only after acquiring the update lock and keeps the update lock until completion. Requests from the same session remain separate queue entries.

Once acquired, **both locks remain held continuously through build → publish → start → HTTP readiness**. The entire update is one protected command; there is no build-lock release between building and publishing, so a concurrent build cannot replace the artifacts selected for publication.

Queue tickets live in `artifacts/<lock-name>.queue/`; registration and handoff use the short-lived `artifacts/<lock-name>.queue.lock` guard. Open file handles identify live requests, so exiting or killing a waiting process releases its ticket and the next participant removes the abandoned entry automatically. A crashed owner also releases the main lock through the OS. Do not delete these files manually. Processes already holding the original lock can finish normally; FIFO applies to invocations using the queue protocol.

TodoGraph's API startup task requests administrator rights through UAC. OpenCode tools run with the rights of the separately managed native service, not the TodoGraph API. Start OpenCode normally before running tasks; inspect it with `opencode service status`. The API remains HTTP-available when OpenCode is unavailable and reconnects when its registration changes. There is no v1 HTTP fallback or fixed OpenCode port. `npm run start:todo-graph` starts only the API in the foreground.

V2 migrates stored v1 sessions itself. TodoGraph retains the original session/message identities and projects the native message, form and permission protocols onto its existing Stage/Inbox contracts. Persisted chat links are resolved through `/api/opencode/chat/{sessionId}` against the current shared address without rewriting task history. The OpenCode browser must be paired separately (`opencode pair`); API Basic authentication does not sign in the browser.

Native-service recovery is separate from application updates. Do not restart it just to apply configuration changes. The old `-RestartOpenCode` update switch and TodoGraph-owned health watchdog are no longer used. A shared-service restart can interrupt every connected client and requires an explicit operational decision.

### Tool-driven task stages (explicit opt-in)

The first tool-driven slice uses a separate task coordinator and bounded executor: current state/materials are read through caller-bound tools, selected exact Markdown editions are assigned explicitly, and publication/transition history is generated by persisted actions. It does not inject all documents/history or treat chat prose as completion. Existing artifact types/versioning and human approval gates are retained; redesigning artifacts is separate work. This slice supports document work only, starts new runs through `POST .../tool-work/start`, and does not migrate active tasks or replace the default start path. See [contract, limits and operational checks](docs/tool-driven-stages.md).

### Run a task's application locally

Project settings show **Действия проекта** from the registered-handle API: the action name and scenario count, with historical authoring descriptions, script contents, paths and static port metadata collapsed under technical details. The old free-text generation report is not presented as current setup instructions. **Предложить улучшение** opens a neutral proposal dialog in self-improvement, retaining the project as context without writing a startup request for the user. The same button on the self-improvement page opens the dialog without project context; there is no permanent composer or launch-specific copy in it.

The existing coordinator can delegate read-only project inspection/script authoring, review the actual saved candidate and register the project's code-defined `launch` handle through the typed API operation. There is no independent generator or manual profile editor. Preparation works before the project has tasks, does not run an application and does not publish an unrelated process revision. Existing project scripts/profiles remain usable without conversion.

The common coordinator worker owns preparation stored in `.todograph/launch/preparation.json`, with process/project/decision identity saved before author dispatch. Self-improvement shows the author's waiting/connection/result state and coordinator registration history. A `Ready` candidate does not modify the live profile or scripts; a separate coordinator decision does. Restart/lost submit uses the same message rather than replaying work, malformed output gets at most one correction, and a newer profile fences publication. Pausing fences the candidate and interrupts its author. Old standalone operations cannot publish after the switch; their native sessions are not silently interrupted merely by retiring the old state.

The **task** page has a compact **Приложение задачи** button. Its launch/stop and live process/port panel is collapsed by default so it does not occupy the workflow area; opening/closing it does not stop the application. **Запустить приложение** executes the shared project script with CWD set to this task's worktree (plus the configured relative service folder): the current Stage's `workingDirectory` handoff, or the legacy worktree path. It does not make a task-specific script copy. The panel explicitly shows **Запущено для задачи «…»** (or **Будет запущено для задачи «…»**), the task's ID and its working directory. Scripts receive `TODOGRAPH_PROJECT_ID`, `TODOGRAPH_TASK_ID`, `TODOGRAPH_TASK_TITLE` and `TODOGRAPH_TASK_WORKTREE` for the actual task being launched. `$PSScriptRoot` is the project's shared script directory; use CWD or `TODOGRAPH_TASK_WORKTREE` for task application paths. The project's main checkout is not used as a fallback working directory. The task panel links back to preparation in the project. **Остановить приложение** terminates the instance's complete process trees. Each service displays its live PIDs, exit code, recent output, and expected ports as free, owned by this instance, or occupied by another process (with owner PID/name). A running process without its expected listener is shown as waiting for ports. TCP listeners are checked for IPv4 and IPv6; an owned port offers an **Открыть HTTP** link, which does not imply an HTTP health check. Status refreshes automatically while the task page is open.

A repeated launch does not create another instance. Conflicting ports prevent launch; stop project instances before editing their shared profile. The project manifest is `.todograph/launch/profile.json`; scripts live under `.todograph/launch/versions/<variant>/service-<n>.ps1`. Saving atomically selects the variant in the manifest, and reading takes script contents from the actual `.ps1` files. File changes affect the profile version, preventing a late AI response from overwriting edits. Legacy `application-profiles/<projectId>.json` beside the database remains a migration source if no project manifest exists; explicit save/start preserves the old source. Windows Job Objects retain ownership of child processes and stop them when TodoGraph API exits; page reload does not stop them. Task launch/status endpoints stay under `/api/projects/{projectId}/tasks/{taskId}/application` (`GET`, `POST /start`, `POST /stop`). The old `PUT application-profile` and `POST application-profile/generate` paths have been removed; `GET application-profile` is read-only.

The host-defined project API is `GET /api/projects/{projectId}/application-handles`, `PUT .../application-handles/launch` with `{expectedVersion,profile}`, `DELETE .../application-handles/launch?expectedVersion=...`, and `POST .../application-handles/launch/invoke` with `{taskId}`. Registration stores scripts without executing them; invocation uses the existing runner and all task/worktree/port/process guards, without an AI call. Creation/replacement/deletion use profile-version CAS and reject live project instances. Deletion removes registration, not historical script files. Coordinator actions dispatch this same typed API service, not shell or model-generated endpoint code. Read-only preparation state is `GET .../application-preparation`.

Launch authoring has no host-injected system instructions or hardcoded startup policy. The request and project instructions determine components, infrastructure (including Docker), port allocation and synchronization. The ordinary request includes only the result/storage interface alongside the assignment. `ports:[]` disables static port monitoring; it does not establish HTTP readiness. `usesProjectLaunchLock` is optional and defaults to false. When scripts declare it true, TodoGraph permits occupied-port waiting only for cooperating managed script-locked instances of this same project. TodoGraph does not implement their queue or verify the declaration. `WaitingForLaunch` is not readiness; other owners retain the port-conflict blocker. Existing OpenCode author sessions retain previously saved context; new author sessions receive no host system policy.

When expected ports are occupied outside that cooperating script-lock case, the task panel offers **Освободить порты приложения…**. It first checks the owners and shows a warning with the affected service/task, entry-point or script path, PIDs and ports. TodoGraph-managed services of this project and verified manual launches can be stopped after **Остановить и освободить порты**; **Отмена** makes no stop request. Manual identification supports project executables, .NET DLL entry points and Node scripts (including relative entries resolved against the real process working directory). A generic `node`/`dotnet` name or an arbitrary project-path argument is not sufficient. Unknown owners and known instances of another project remain running and are listed separately.

Confirmation is short-lived and task/project-bound. The server rechecks port owners, process creation identity, project membership, launch identity and profile version before stopping anything. Changed or expired plans require another preview. A managed service's job tree is terminated; a manual action terminates the listed owning processes. This does not automatically start the requesting task's application or manage external supervisors. The endpoints are `POST .../application/port-stop/preview` and `POST .../application/port-stop/confirm` with the returned `confirmationId` and `confirmed:true`.

`GET /api/projects/{projectId}/application` is the read-only discovery entry point: saved profile/scripts, registered launch handle, usage instructions, and tasks with their effective worktree plus relative status/start/stop URLs. Process IDs, ports, exit codes and logs come from each task's status URL. Discovery never starts an application; starting remains task-scoped, with no fallback to main.

Stage agents receive exact PowerShell requests for project discovery, task status, start and stop, bound to their project/task and the API's actual local HTTP address, on initial work and same-chat continuation. Agents must use the saved profile instead of inventing startup commands or executing scripts directly. Missing setup, startup errors and non-cooperating occupied ports are blockers, not permission to change scripts/ports or stop other processes. These capabilities do not approve a test plan or trigger automatic launch. Process/TCP status is not proof of HTTP readiness or a passed test. No MCP integration is required.

Verify agent delivery and execute those exact requests against an isolated host and a real task-worktree HTTP listener (no model or browser required):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <unique-session-id> -Command 'dotnet run --project tests/AgentApplicationLaunchSmoke'
```

The operational smoke test starts real child listeners and checks the HTTP API plus the built Angular page in visible maximized Google Chrome, with a separate narrow-window layout check:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <unique-session-id> -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ProjectApplicationHandlesSmoke -- <path-to-playwright-package> }'
```

Preparation uses the coordinator's configured model. Its typed `prepareApplication` assignment preserves user composition constraints: `requiredServices:[]` permits contextual inference; a nonempty list requires exact names. Missing human choices go through existing Inbox questions. `WaitingForUser` is a normal wait. The replacement smoke uses controlled model/author adapters with real HTTP/SQLite/worker/Windows execution; it is not a live-model proof of arbitrary generated scripts. Details and repeat commands: `tests/ProjectApplicationHandlesSmoke/README.md`. The existing `TaskApplicationSmoke` remains a focused runtime/process-ownership regression suite; old standalone generation experiments have been retired.

### Scripted UI verification

The standard development process now has **Тестирование UI: Playwright-сценарии** immediately after **Реализация: UI**. After implementation, the agent first saves an executable Playwright scenario and `UiTestPlan.md`, then runs it and publishes `UiTestResults.md` with commands, actual assertions/results and diagnostics. UI defects route back to UI implementation and then through the same tests again; successful or explicitly inapplicable UI verification continues to the general verification Stage. The change is versioned in the process catalog and captured by new runs.

### Answer process questions in Inbox

The independent Inbox module owns notification storage, the `/api/inbox/entries` feed and request/reply API. Any local session can publish `POST /api/inbox/notifications` without a task; the UI displays safe text and durable read state. `POST /api/inbox/access-requests` evaluates the real native session policy and returns `202/ask`, not a grant. Unlinked native sessions and loaded subdirectories are discoverable; only proven current-task links enrich their cards. New read-only launch authors ask through Inbox for external directories/skills. Existing sessions are not silently re-permissioned. API, boundaries and repeat checks: [docs/inbox-module.md](docs/inbox-module.md).

The **Входящие** card **Для продолжения нужны ваши данные** accepts replies directly: enter **Ваш ответ** and click **Продолжить этап**, or use **Запрос непонятен** to ask the agent to reformulate its question. Both continue the existing Stage chat. Configured Stage forms expose the same fields, explicit intent/approval buttons and review evidence as task progress. The task link remains available for reading documents and history; submissions retain the displayed document-version IDs.

Polling an unchanged card preserves its draft. A failed send preserves input, and an already answered/replaced question cannot submit that draft to a newer wait. The new routes under `/api/inbox/processes/{requestId}` load the form and submit `/reply`, `/reformulate` or `/continue`, rechecking the exact pending request under the per-task change lock. Other lifecycle states remain informational.

### VK for TodoGraph Inbox

VK works alongside Telegram, with independent connection settings. Open **Настройки → VK**:

1. Create/use a dedicated VK community. Enable community messages and bot capabilities. Under **Работа с API**, create a **community access token** with messages permission. Enable **Bots Long Poll**, API **5.199**, and the **message_new / Входящее сообщение** event. Do not use a personal account token.
2. Enter the positive numeric community ID (without `club` or `-`) and token. Optionally set the TodoGraph URL reachable from your phone, then click **Подключить VK**.
3. Open the community dialogue and send the displayed `/start <one-time code>` command. It expires after 15 minutes and binds one personal recipient only. Keep it private. Reconnect with the token to generate a new command.
4. Wait for **Уведомления и ответы включены**, then send **Тестовое сообщение**. **Отключить** removes the VK token and stops VK polling, leaving Telegram unchanged.

The running API polls Bots Long Poll without a public webhook or browser tab. Permission choices, question options, multiple/custom answers and process forms/explicit approval actions are supported. Custom text must use VK **Ответить** on the current question message; unthreaded text is never treated as approval. Option lists are paged to fit VK's inline-keyboard limit. After a response from VK, Telegram, Inbox or task progress, the original prompt is updated with the accepted answer/status. If VK prohibits editing an old message, a new current question or final summary is sent instead. Old controls cannot approve a different interaction/document version.

Tokens use ASP.NET Core Data Protection and are never returned by the settings API. Preserve the host user's key ring when moving the installation. Recipient, cursor, draft answers and delivery receipts survive API restarts. VK `random_id` suppresses retries of the same prompt within VK's deduplication window; delivery is not guaranteed exactly once across arbitrarily long outages. If Long Poll history expires, current Inbox requests are delivered again as needed and a connection warning asks you to resend an unconfirmed answer.

### Telegram notifications for TodoGraph Inbox

1. Create a bot with Telegram's **@BotFather** and copy its token.
2. In TodoGraph, open **Настройки → Telegram**, enter the token and click **Подключить бота**. Optionally enter the TodoGraph base URL reachable from your Telegram device to include task links.
3. Click **Открыть бота и нажать Start**, then press **Start** in Telegram. The personal binding link expires after 15 minutes and can bind only one private chat. To generate another link, enter the token again.
4. Wait for **Уведомления включены** and use **Тестовое сообщение** to verify the recipient. **Отключить** removes the token and stops Telegram polling/notifications.

The running TodoGraph API polls Telegram every five seconds; no public webhook or open browser tab is required. Use a dedicated bot without another `getUpdates` consumer/webhook. Notifications cover the same current OpenCode questions, permission requests and process states shown in **Входящие**, including outstanding items when the chat is first connected. Messages include the task caption and request text. The bot token is protected with ASP.NET Core Data Protection, never returned by the settings API, and cleared from the input after saving. Preserve the host user's Data Protection key ring when moving/backing up the installation, or reconnect the bot afterward.

Reply directly in the bound private Telegram chat:

- **Permissions:** use **Разрешить один раз**, **Разрешать всегда** or **Отклонить**.
- **Questions:** use option buttons or Telegram's **Reply / Ответить** on the question message when custom answers are allowed. Multiple-choice questions collect selections until **Готово**; custom text adds/removes a selection. Requests containing several questions show them one at a time and send the complete ordered answers only after the last question. **Отклонить запрос** rejects the whole native request.
- **Process questions:** Reply with text to a plain wait. For a configured form the bot asks for fields one at a time, then shows the same intent/approval actions as TodoGraph. Required fields/checkboxes retain domain validation. Approval requires its explicit button and stays bound to the displayed interaction and document versions; use the task link to review documents before approving. Other lifecycle states (errors, completion, stopping) are informational.

Messages must be replies to the current question prompt; unthreaded text is never assigned to an arbitrary task. Only the bound private recipient can submit. Drafts survive API restarts. Buttons/replies for an already answered, stopped, changed or replaced interaction cannot resume a newer wait. OpenCode failures leave the answer retryable with an explicit failure message. Existing notification-only receipts receive one new interactive message for each still-pending answerable request after upgrading.

Questions awaiting input are headed **🟡 Надо решить**. After a reply from Telegram, Inbox or task progress, the bot edits the original message to **✅ Решено** with the actual accepted answer and removes its buttons. Rejections and reformulation have distinct labels. Multi-step prompts show saved input while gathering the whole response, then all known prompts are finalized; final edits retry across restarts without submitting the business reply again. A request closed outside TodoGraph without a recorded answer is labelled closed with answer unavailable rather than displaying an invented response.

Delivery receipts and Telegram update offsets survive API restarts. Failed deliveries retry; acknowledged messages are not resent on each refresh. As Telegram has no send-message idempotency key, a crash between Telegram accepting a message and saving its receipt can produce a duplicate.

### Install MCP in a project repository

> **Исторические инструкции standalone Boy Scout ниже выведены из эксплуатации.**
> Не запускайте старые API/UI/CLI worker и не используйте SQLite как fallback.
> Действующий контракт и команды Boy Scout приведены в README пакета выше.

1. Publish the MCP from the Boy Scout checkout with `npm run publish:mcp`.
2. Start the Boy Scout site and open it in a browser.
3. In Projects, add the target repository as a local project using its existing directory path.
4. Select that project, open its settings, choose **Подключить MCP и ссылку на сайт к репозиторию**, and enter the repository root.
5. Review the preview and confirm it in the UI.
6. Restart OpenCode in that repository so it reloads `opencode.json`.

The setup adds a project-local `boy-scout` stdio MCP entry to `opencode.json`, creates a `boy-scout.cmd` shortcut on Windows (`boy-scout.sh` on Unix-like systems), and excludes those local setup files through `.git/info/exclude`. It does not copy Boy Scout into the target repository, commit configuration, expose credentials, grant AI read consent, or start the site. If Boy Scout MCP is already registered globally in OpenCode, disable the duplicate global entry separately. To remove the project installation, remove its `boy-scout` entry and shortcut; `.git/info/exclude` can be edited manually.

### Run the site in the background on Windows

The background worker is hosted by the Boy Scout API process. Run that API at user logon with Task Scheduler; do not register the stdio MCP server as a background task because OpenCode starts it when needed. Run the following in PowerShell from the Boy Scout checkout after publishing:

```powershell
$root = (Resolve-Path .).Path
$action = New-ScheduledTaskAction `
  -Execute "dotnet" `
  -Argument "`"$root\artifacts\api\BoyScout.Api.dll`" --contentRoot `"$root`" --urls http://127.0.0.1:5187" `
  -WorkingDirectory $root
$trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskName "BoyScout" -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Description "Local Boy Scout site and background worker"
Start-ScheduledTask -TaskName "BoyScout"
```

The task runs as the current user after sign-in, uses that user's local database/configuration, and restarts after a process failure. Visit `http://127.0.0.1:5187` to verify it started. Stop it with `Stop-ScheduledTask -TaskName "BoyScout"`; remove automatic startup with `Unregister-ScheduledTask -TaskName "BoyScout" -Confirm:$false`. Do not run both the scheduled task and `npm run start:ui` at the same time because both need port 5187.

For a foreground/development run, use the API and Angular dev server instead:

```text
dotnet run --project src/BoyScout.Api --urls http://127.0.0.1:5187
```

In another terminal, from `web-ui`, run `npm start`; the dev UI is at `http://localhost:4200` and proxies API requests to the local host.

## Commands

```text
npm install
npm --prefix web-ui install
npm test
npm run start:mcp
npm run test:mcp
npm run publish:ui
npm run start:ui
npm run publish:todo-graph
npm run start:todo-graph
dotnet test BoyScout.sln
```

The HTTP API is intended for localhost only. Non-loopback API requests are rejected; browser writes from unrelated origins are rejected as well. Do not expose the site through a public reverse proxy.

The current release preserves the original four MCP tools:

The MCP process does not retain its caller's worktree as its operating-system
working directory. It captures the original startup directory as the logical
project context: omitted `project` in `boy_scout_add` and relative paths in
`boy_scout_add` / `boy_scout_list` still resolve there, even if the folder is later
removed. Omitting `project` in `boy_scout_list` still lists all projects. Relative
`BOY_SCOUT_DB` / `BOY_SCOUT_CONFIG` overrides are resolved before detaching the CWD;
the host content root is the MCP package, not the caller's project. This does not
release unrelated application handles or authorize stopping OpenCode sessions.

Regression: `tests/mcp-worktree-release.mjs` exercises a real stdio MCP and an
isolated database, removing an owned empty startup folder while connected and
after a second instance starts. Run through `scripts/invoke-verify.ps1`, with
`BOY_SCOUT_MCP_DLL` pointing to a separately prepared package. Existing MCP
processes must reconnect to adopt a new package; a build alone does not update
their runtime. Do not overwrite assemblies used by live instances.

- `boy_scout_add`
- `boy_scout_list`
- `boy_scout_get`
- `boy_scout_update_status`

### Shared MCP connection in OpenCode V2

OpenCode normally starts a local MCP process for each loaded directory. To share
one connection between directories on the same machine and OpenCode server, use
`pool: true`, an identical fixed `cwd`, and opt into Boy Scout's shared mode:

```jsonc
{
  "mcp": {
    "servers": {
      "boy-scout": {
        "type": "local",
        "command": ["dotnet", "C:/absolute/path/to/prepared-mcp/BoyScout.Mcp.dll"],
        "cwd": "C:/absolute/path/to/prepared-mcp",
        "environment": { "BOY_SCOUT_MCP_SHARED": "true" },
        "protocol": "2026-07-28",
        "pool": true
      }
    }
  }
}
```

The installed .NET MCP SDK already supports this protocol; no extra server or
dependency is needed. The fixed directory must exist and must not be a disposable
worktree. Command, cwd, environment, protocol, and timeouts must match to share.
Do not enable pooling with a fixed cwd without shared mode: the standalone default
project would otherwise be that directory rather than the calling project.

In shared mode `boy_scout_add` requires an explicit, fully qualified `project`
path. Missing, empty, and relative paths fail before storage is modified.
`boy_scout_list` accepts only absolute filters, or no filter to list all projects.
Server instructions and tool descriptions explain this before calls, including
after reconnection; the Boy Scout Report skill also requires explicit projects.
Standalone mode keeps the existing default/relative-path behavior. Shared mode
does not grant access, treat session metadata as authorization, or change storage.

Regression: run `node tests/mcp-shared-connection.mjs` through
`scripts/invoke-verify.ps1`, setting `BOY_SCOUT_MCP_DLL` to a separately prepared
package. It checks the actual new-protocol discovery, instructions, independent
projects over one stdio transport, and rejection without unintended writes.
OpenCode pooling itself must additionally be checked in the running OpenCode.

## Notes and tasks

Open `http://127.0.0.1:5187` after publishing and starting the UI. The Russian interface keeps raw notes separate from implementation-ready tasks:

The Projects sidebar can create a local project by name and an existing directory path before it has any notes. A path already linked to another project cannot be added again. `POST /api/projects` accepts `{ "name": "...", "path": "..." }`. `GET /api/tasks` returns cursor pages (`items`, `total`, `nextBefore`) with optional `projectId`, `status`, `query`, `before`, and `limit` (1-100); the task list requests more pages only on demand.

"Настроить репозиторий" previews and confirms a local OpenCode MCP configuration and a shortcut to the common site in a chosen Git repository. It records the project in SQLite, adds the setup files to that checkout's `.git/info/exclude`, and does not copy the site or put secrets in the repository. Publish the MCP with `npm run publish:mcp` first and restart OpenCode after installation; an existing global MCP registration must be disabled separately if it duplicates the project entry.

"Хранилище и имя" sets the installation name used on new notes and on human-confirmed tasks. The Firebase form stores service-account credentials in the per-user local config (DPAPI-protected key on Windows) and checks access by listing remote projects. A successful check does not switch any notes or tasks to Firebase. `BOY_SCOUT_CONFIG` can override the config path; with `BOY_SCOUT_DB` set, the default config lives beside that database.

With Firebase access checked, the selected project's settings panel can create and list shared Firebase projects, bind an existing directory on this computer, and grant this installation separate AI read consent. A changed binding revokes that consent. The general installation backend remains SQLite; the per-project Firebase write flag only affects new notes from an explicitly enabled binding. Do not grant AI consent on another computer without checking its local binding.

Select a project to open its settings for AI access, repository setup, remote path binding and transfer preview. A queued note without AI read consent explains why it cannot be processed; the global automation toggle does not grant consent. To activate Firebase for new notes, open the bound Firebase project's settings and run the two-stage preflight/confirmation. The preflight checks the local project snapshot, remote note/task counts, worker availability, AI-read consent and conditional Firebase write access; confirmation rechecks the snapshot token. It does not migrate or delete existing records. After confirmation, new MCP notes for that local path are stored in the bound Firebase project. Existing notes and tasks remain in SQLite. Firebase notes/proposals and tasks are reviewable in the project's Firebase panels; the SQLite workspaces remain available for local history.

With credentials saved and a remote project bound to a local path, a local note detail panel can also copy one note to Firebase independently of project activation. This copies the note's fields, status and timestamps only; its proposal and task are not copied, and the local note is not deleted. The import is idempotent, so retrying it does not create a duplicate.

The panel can preview a local project's complete v16 data graph: report, proposal, task and link counts plus a deterministic snapshot checksum. This preview is read-only and separate from per-note copy. The production worker claims consented Firebase notes under per-note leases and persists outcomes with project-root CAS; Firebase decisions and tasks remain remote while older SQLite records remain local.

1. MCP records a raw note in SQLite by default, or in Firebase when that local project has explicitly completed activation.
2. A read-only OpenCode agent checks whether the finding still exists in the current project.
3. A current finding recommends a Russian task draft; an obsolete finding recommends rejection with a separate Russian final reason; an inconclusive check remains unverified.
4. Every recommendation waits for human review while the worker continues with other eligible notes.
5. Human confirmation either creates a `todo` task and resolves the note or rejects the proposal and dismisses the note.

A user may submit a specific rejection reason with `POST /api/notes/{id}/rejection-review` for a local note, or the corresponding project-scoped `/api/remote-projects/{projectId}/notes/{noteId}/rejection-review` route for a Firebase note. The request requires existing per-project AI read consent, returns a proposal in `queued` state, and does not grant consent. OpenCode checks that exact reason after claiming it. An obsolete Firebase recommendation remains ready until its bound project-scoped `confirm-rejection` route confirms it; a current recommendation creates a remote task after explicit human confirmation, while an unverified result has no recommendation.

A reviewer can return a local `ready`, `unverified`, or `failed` proposal with `POST /api/notes/{id}/clarification`, or use `/api/remote-projects/{projectId}/notes/{noteId}/clarification` for a Firebase proposal. The trimmed instruction is limited to 2,000 characters, requires existing project AI-read consent, clears the previous generated result, and queues the same proposal for an independent check that addresses the clarification.

Returning a processing proposal to the queue, retrying a ready, failed, or unverified proposal, restoring a rejected note, or reprocessing a completed note requires a non-empty JSON `comment` (maximum 2,000 characters after trimming). The queued proposal carries this comment to the next OpenCode verification. The UI also requires a comment for returning a proposal for clarification.

New task drafts and confirmed tasks have a separate `currentConsequences` field for independently verified consequences of the current behavior. It is distinct from the source note's impact and the proposed implementation description; tasks created before schema v12 keep this field null.

The note workflow API exposes the user-facing review states `queued`, `checking`, `awaiting_decision`, `processed`, and `rejected`. Use `POST /api/notes/workflows` with `{ "ids": ["BSR-000001"] }` for up to 100 notes, `GET /api/notes/{id}/proposal` for the full proposal (`204` means the note exists without one, `404` means the note is missing), and `POST /api/notes/{id}/restore` to reopen a dismissed note whose proposal was rejected.

`POST /api/notes/{id}/reprocess` reopens a resolved note, deletes its exclusive linked task and link, and returns `{ workflow, proposal, deletedTaskId }` with the clean proposal queued again. It returns `409` unless the note has exactly one linked task, that task has exactly one source note, and any existing proposal is confirmed. Reprocessing does not grant project AI access, so the worker skips the queued proposal until access already exists or is granted separately.

Task creation is never automatic. Only one consented proposal is processed at a time; ready proposals remain available for human review without blocking the worker.

`POST /api/task-proposals/{id}/requeue` cancels the active generation after atomically returning its `processing` proposal to `queued`. Both proposal confirmation endpoints and requeue return `409` when the proposal is missing or in an incompatible state. Proposal responses expose `recommendedAction`, `finalRejectionReason`, Russian localized report fields, the submitted rejection reason, and independent verification separately.

Background processing is enabled by default and can be paused or resumed from the UI. The setting persists in SQLite. Set `BOY_SCOUT_AI_ENABLED=false` to hard-disable it, `BOY_SCOUT_AI_TIMEOUT_SECONDS` to change the 180-second timeout, or `BOY_SCOUT_OPENCODE_COMMAND` and `BOY_SCOUT_OPENCODE_CONFIG` to override the CLI integration.

Each background verification runs `opencode run --title "BoyScout: verification BSR-..." --format json`. Its session is retained for inspection, including after an invalid result, failure, timeout, or cancellation. The worker does not delete or guess session IDs.

Reports remain available through OpenCode as well, for example:

```text
Show the latest Boy Scout Reports.
Show open Boy Scout Reports for the current project.
Open BSR-000171.
```

The database can also be opened with a SQLite client at `%LOCALAPPDATA%\boy-scout-mcp\reports.db`.

## Structure

- `src/BoyScout.Core` contains the new shared .NET storage and migration code.
- `src/BoyScout.Mcp` contains the active .NET stdio MCP server.
- `src/BoyScout.Api` contains the local HTTP API, OpenCode worker, and production UI host.
- `web-ui` contains the Angular notes-and-tasks desk.
- `.opencode/opencode.triage.json` defines the read-only relevance and task-draft agent.
- `opencode/skills` contains the globally registered Boy Scout skill.

Schema versions 13 and 15 remain in the migration chain for existing databases. Version 14 groups Git worktrees under one project and merges local notes, tasks and paths into the project with the oldest ID without transferring AI access from duplicates. Version 16 records local note copies in Firebase. Version 17 removes retired delivery tracking while preserving reports and Firebase transfer markers; old reports retain their stored Boy Scout status. Configure the local BoyScout name and Firebase service-account fields in the site; the key is DPAPI-protected on Windows. Firebase writes remain off until explicit project preflight and confirmation, and per-project AI-read consent is required before a queued note can be claimed. Before any future bulk migration, run `npm run backup:db`. Publish server changes with `npm run publish:mcp` before restarting OpenCode.
