# Real PluginCatalog isolated lifecycle

## Coordinated retirement startup/recovery — source ITR-057/058

`run-retirement-startup.ps1 -Output <fresh>` under invoke-verify publishes exactly six
owned generic DLL fixtures, then tests no evidence, unresolved pair/dependents, malformed
claim, unattributed root entry and ordinary-update UUID refusal. Constructor logs/slots/
routes verify refusal before private code execution; healthy neighbors remain callable.

`--retirement-artifacts <owned-PS-proof>` checks exact production-helper pending/audit
artifacts from PluginPackageUpdateSmoke with the actual host evidence reader. It does
not execute those inert filesystem fixture DLLs or clear their pending evidence.

`--retirement-recovery-restart <prepared-binary-root>` uses two actual hosts and the
CurrentUserOnly maintenance pipe. The first produces a real original RestartPrepared
receipt; after its shutdown, the second tests addressed recovery under two own held
Exclusive fixture leases. Missing evidence, a live generation, malformed claim, new
UUID/version and missing leases must refuse. Recovery/cancel may neither activate the
fenced pair nor clear pending evidence. This internal administrative seam is not an SDK
grant or an application Stop/rollback command. It does not initialize production data.

## Consumer generation/worker mutation — ITR-045

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'pwsh -NoProfile -File tests/IsolatedPluginRuntimeSmoke/run-consumer-mutation.ps1'
```

Own actual DLL/API/worker + controlled host-only policy. Missing policy refuses
callback; selected guard is required before first durable pin; missing/disabled/
dependency/malformed context/changed policy fail before effects. Delayed private
acquisition, callback/finally, guard cleanup and policy cleanup pin both generations;
mixed1worker+3API fills shared4active/0waiting before policy. Caller cancellation
does not release early. Six consumer and six owner collections with retained
tasks/errors; old generation import cannot enter replacement. Full shutdown signals
mutation cancellation while worker stoppingToken is still live, waits gated finally,
and refuses new mutation without Stop. Test-only reflection reads host generation
identity, never modifies it or private framework caches.
Evidence: `artifacts/consumer-worktree-mutation/<UUID>/proof-<UUID>/result.json`.
This is NOT production SQLite/binding/Git/ProcessRun policy, removal integration,
canonical kit proof, an offline verifier profile or installation.

## Owner mutation guard — ITR-042

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'pwsh -NoProfile -File tests/IsolatedPluginRuntimeSmoke/run-mutation-guards.ps1'
```

Собственные private DLL/host/DI/HTTP, без установки: strict scoped export/metadata,
missing/disabled/dependency/ownership, повтор availability после held acquisition,
host callback под FileStream guard, cancellation без раннего release, held callback/
async disposal блокируют reload, общий предел4active/0waiting, retained Tasks/errors
и6actual owner collections, shutdown ждёт callback без process Stop.
Результат: `artifacts/isolated-worktree-mutation/<UUID>/proof-<UUID>/result.json`.
Не тестирует consumer import ITR-045/durable binding ITR-043/actual removal,
не подключает canonical kit или настоящие SM ресурсы. Workshop offline verifier
не получает новый runtime profile от этого native proof.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/IsolatedPluginRuntimeSmoke/run.ps1'
```

Owned fixture packages only; never installed in the user's TodoGraph. Publishes
two DLL versions and startup/worker/invalid-export/unsafe-binding variants under
one verify lock. Runs real PluginCatalog, private Generic Hosts, routing and HTTP.
Results: `artifacts/isolated-plugin-runtime/<id>/result.json`.

Checks: no private worker registration in root DI; default/explicit backend startup
refused without loading its DLL, UI-only defaults and assets preserved;
unknown mode and replacing/exporting host capability refused; host project/origin/
disabled guards survive private routing; separate request scopes and durable data;
request and delayed response-OnCompleted leases; six collected retired generations
before host-owned publisher callback; live-worker timeout blocks replacement; unsafe
binding retains its old code and blocks publisher/new code rather than accumulating
generations; ordinary host restart reads the updated installed package. Package
preparation accepts isolated-v1 without installation and rejects invalid/null/case
mode or a missing DLL.

Existing project-scoped plugin tests and actual workshop pre-work delivery are run
separately. `dotnet run --project tests/PluginWorkshopSmoke -- --verification` also
checks compiler/HTTP/Stop/replay/permissions through the current bounded verifier.
`--isolated-verification` proves generated JSON/private workers/six collections and
refuses private reflection leaks, non-draining workers and author analyzers;
dependencies/exports without dedicated capability fixtures remain compile-only Blocked.

The original lifecycle fixture is host-internal, not a UI installation workflow.
The separate external CLI scenario below adds the bounded maintenance path; it does not migrate bundled
packages or expand native permissions. The separately agreed ITR-029/030 verifier
permits only the fixed .NET10 framework JSON generator, not author generators.
See `docs/isolated-plugin-runtime.md` and the ITR-007 evidence record.

## Durable runtime/startup integration (ITR-011)

`run.ps1` also runs `--transaction <owned-binary-root>` using the same independently
published fixture DLLs. This is a real host-owned transaction, not a mocked reload:

- old request/generation → stop/collection → latest package-data capture → directory
  publication → durable ExecutionPossible → new DLL constructor → Running/Completed;
- the new fixture constructor asserts the journal was already ExecutionPossible;
  HTTP reads verify DLL version changed without restarting core or the neighbor;
- a **real host process is killed inside the new DLL constructor**, after it checks
  the persisted intent; another host startup must fence that DLL, not execute it;
- startup fences Preparing/Prepared/Ready/PreviousMoved/Published/ExecutionPossible,
  corrupt/missing journal, including when the installed directory is absent;
- the unaffected private-lifecycle plugin remains callable; addressed catalog error names
  the operation/journal; no affected constructor/API/runtime is started;
- explicit abandon of pre-publication or restore before execution allows the old
  DLL on a later normal startup; post-execution file-only rollback stays forbidden;
- an unrelated store and the former trusted callback seam cannot bypass the fence.

Evidence: `<owned-binary-root>/durable-runtime/result.json`. Preparing/corrupt/missing
states are fixture-created simulations; the constructor crash uses a real killed
child process. The hooks exist only in fixture source, never in the host or an
installed package. No HTTP/named-pipe updater or CLI is opened by this test. Host-owned
cross-process admission remains a mandatory later boundary before external exposure.

## Assignment-guard export (ITR-015)

`run.ps1` дополнительно собирает guard fixture DLL и запускает `--guards <root>`.
`AssignmentGuardScenario.cs` проверяет настоящий root `GetServices<IPluginAssignmentGuard>()`:
там только host proxy, actual guard живёт в новом private scope на каждый вызов.
Проверяются missing/undeclared/duplicate/keyed/singleton регистрации, чужой PluginId,
пустой Contract и unknown/duplicate/null/startup exports (до constructor/worker).
Ownership/project disabled/dependency disabled/request PluginId mismatch отказывают до guard.
Held validation **и held async disposal** блокируют unload/publication; новые вызовы
во время drain не принимаются, deadline возвращает старое поколение в Running.

Результат включает 6 reload/collection при удержании root proxy, завершённых Tasks,
санитизированных ошибок/cancellation/dispose failures, затем ещё одну замену с другим
Contract: старый scoped proxy не переносит согласование, свежий получает новый текст.
Guard меняет свою копию JSON context, исходный объект остаётся неизменным. Проверяется
actual DLL через HTTP, неизменность exports для filesystem transaction и PS installer
snapshot validation. Пакеты не устанавливаются в пользовательское приложение.

Evidence: `<root>/guards-<id>/result.json`; повтор всей цепочки — команда выше.
Host/SDK bridge не означает миграцию git-changes/gitlab-comments либо поддержку
engine/provider/process handles и не превращает bounded workshop verifier в isolated
lifecycle runner. Заявления о публикации/ограничениях — ITR-015.

Installed read-only проверка host/instructions/Info/API/catalog и, по параметрам,
сохранения версии/принадлежности уже установленного пакета:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/IsolatedPluginRuntimeSmoke/installed-exports.ps1 -ExpectedPluginId application-launch -ExpectedVersion 1.2.0 -ExpectedProjectId 37db93da-0111-4b8f-ba22-db7b003d91bb'
```

Параметры Expected* — проверяемый снимок конкретной установки, не hardcoded
проектная логика host; актуализируйте их после отдельно согласованного обновления.
Без Expected* остаются общие read-only проверки. Evidence —
`artifacts/plugin-export-installed/<id>/result.json`, плюс результаты двух node smoke.
Это не тест guard-вызова в production: тестовый guard-пакет туда не устанавливается.

## External local maintenance CLI (ITR-012)

`run.ps1` publishes `worker-v2`, builds the actual Release AppHost client-only mode
and runs `--maintenance <owned-binary-root>`. It uses isolated copied workspace
wrappers/lock roots, never production deployment locks in its children. All work
runs under the outer invoke-verify lock; child PS commands are fixture file gates,
not real application builds/updates.

Five end-to-end scenario groups cover:

- actual AppHost Info and Update CLI through a same-user/elevation local named pipe;
  client-only mode does not create its configured DB or initialize a second server;
- CLI process killed while the old request drains: host PID still owns Shared gate,
  a second plugin updates concurrently, same ID waits FIFO, a queued full PS writer
  is not bypassed; real DLL/HTTP/latest data change without core/neighbor restart;
- exact Update and Recover replay, wrong payload/foreign catalog/unknown command/
  oversized frames, concurrent recovery denial, and server survival after bad clients;
- pinned source SHA changed while queued: rejection before old generation stop,
  new UUID cannot bypass the pending journal, explicit Recover abandons the operation;
- host process killed inside the new DLL constructor: durable status after restart,
  no blind replay or file-only rollback after ExecutionPossible, affected API fenced;
- simulated Published interruption: external Recover restores original files and
  explains that the already-fenced API requires a separately selected restart.

Evidence: `<owned-binary-root>/maintenance-<id>/result.json`; failure details are
preserved alongside as `failure.txt`. The five groups include the related assertions
above; a simulated filesystem window is not called a kill inside that window.

Host locality checks the OS `ERROR_PIPE_LOCAL=229` result, not a caller-controlled
computer name; unknown/native remote-name results fail closed. The fixture tests
that classification and an actual local OS handshake. Cross-account/elevation and
another physical computer are not impersonated and remain unverified negative
environments. No bypass flag exists in the production host.

Installed read-only check after standard publication:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'npm.cmd run update:todo-graph-plugin -- -Action Info -SessionId <your-session-id>; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node tests/PluginWorkshopSmoke/autonomy-installed.mjs'
```

Info/Status are read-only. Actual Update/Recover must run outside wrappers because
the host owns admission; source workshop never receives these as tools. No test
package is installed/updated in the user's running TodoGraph.

Сохраняемая самостоятельная installed проверка с JSON evidence (Info/UTF-8/API/catalog):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'node tests/IsolatedPluginRuntimeSmoke/installed-maintenance.mjs'
```

Результат: `artifacts/plugin-maintenance/installed-<id>/result.json`. Это только
read-only доступность production канала; actual Update/fault доказательства принадлежат
owned native fixture, не скрытой установке тестового пакета в production.

## Installed backend-loader cutover (ITR-031)

`host-cutover-installed.mjs capture|check <unique-output>` checks JSON/content-type/shape,
all eight exact clean package inventories, installation/disabled bytes, configured project
preferences and saved launch binding across the explicit host update. It never issues
Start/Stop, changes settings, submits prompts or rewrites the original before capture.

This production interval includes a separate git-changes1.0.2→1.0.3 scoped update.
The original strict check is a retained refusal, not an eight-unchanged PASS. The separate
`check-accounted <output> <exact-journal>` mode requires that exact Completed operation,
matches its original to the preserved before and its next snapshot to the explicit prepared
package/installed files, then verifies the other seven and all preferences/markers/binding.
Evidence: `artifacts/host-cutover-installed-82a4d1f6/`, details in ITR-031.
Do not use this historical operation as a generic bypass for later changes.
# Адресная проверка membership import — ITR-030

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'pwsh -NoProfile -File tests/IsolatedPluginRuntimeSmoke/run-membership-imports.ps1'
```

Публикует только две собственные fixture DLL в новый output, затем actual private
HTTP/DI проверяет IGitWorktreeMembershipReader import, отказ без capability,
project ownership/disabled и6collected generations при сохранённых completed tasks.
SDK service здесь controlled fixture, не native Git: настоящий Git/метаданные/лимиты
проверяются отдельно `tests/WorktreeCatalogSmoke -- --membership`. Ничего не
устанавливает в рабочее приложение и не запускает ServiceManagement.
