# External package update smoke

## Full updater retirement orchestration — ITR-060

Run `powershell.exe -NoProfile -File tests/PluginPackageUpdateSmoke/full-retirement-updater.ps1`
inside `invoke-verify.ps1`. Seven owned cases execute a copy of the actual installer
with only its literal port redirected to an unused fixture port. The production
package/retirement validators, file moves, journals and error/recovery branches are
unchanged. Host build, elevation, Task Scheduler, readiness and native admission are
mocked; inert fixture DLLs are never executed. No production service is touched.

Cases: complete command-only replacement/retirement; preparation failure and unconfirmed
admission before Stop; a real locked fixture file causing rename failure; start failure
after durable ExecutionPossible without file rollback; addressed whole-pair recovery;
refusal of recovery after ExecutionPossible. Original pair/version/UUID/session,
prepare → admission → Stop, execution fences before Start and retained history are
checked. Native admission/pipe and actual root application freeze are separately
verified by IsolatedPluginRuntimeSmoke and LaunchProviderRuntimeSmoke. This wiring
proof is not an end-to-end production installation or evidence of live quiescence.

## Command-only coordinated retirement — source ITR-056/057

`coordinated-retirement.ps1 -Output <fresh> [-CommandOnly]` runs owned inert filesystem
fixtures with the production helpers. Managed engine+provider mode is preserved;
command-only requires the real manifest validator/guard and refuses remaining managed
consumers, dependencies on the retired ID, a fake contract and mixed managed exports.
All three rename faults, data/disabled/original changes, pre-execution whole-pair restore
and refusal after ExecutionPossible are covered. No real DLL/process/installed file is touched.

The pair now requires a saved original `-OperationId`; pending evidence is written to
the existing canonical retirement namespace before the first move. Complete publication
intent/whole-pair restore archives it in the transaction, retaining audit/backups and
removing only exact empty namespaces without recursive deletion. A single child restore
cannot claim to recover the pair. Old pre-operation draft journals are not silently upgraded.

`IsolatedPluginRuntimeSmoke --retirement-artifacts <filesystem-proof-output>` consumes
these exact helper artifacts with the actual host reader: pending fences both exact IDs;
restored/committed evidence does not remain pending. Actual private DLL/API/constructor
startup fencing is separately repeatable through `run-retirement-startup.ps1` in that
test directory. These component proofs do not establish production cutover or readiness
of a publisher not yet connected to the standard full updater.

Из `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginPackageUpdateSmoke/filesystem.ps1; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginPackageUpdateSmoke/build-fixtures.ps1; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginPackageUpdateSmoke'
```

`filesystem.ps1` использует production-helper над собственными временными каталогами:
new-ID baseline; original/new snapshots; global/project; data/empty directories;
exact metadata/disabled; obsolete managed code; modified installed/staged/baseline;
data collision; wrong version/downgrade/ID; forged metadata/disabled; reparse;
duplicate apply; explicit unchanged-tree restore; отказ rollback при новых данных
или неподтверждённой совместимости внешней БД; partial swap/recovery.
Fault injection — локальное переопределение только filesystem primitive в процессе
теста, не production-параметр обхода проверок.

The default compatible isolated-update guard is also checked: without the explicit
recovered-operation repair path it still refuses the full updater before stop.
Addressed restart proof's14read-only positive/negative tree/journal/receipt cases
are in `tests/ScopedPluginTransactionSmoke/RestartRecoveryChecks.cs`; actual chosen
restart/publication remains an operational verification, not a filesystem claim.

`build-fixtures.ps1` собирает две настоящие DLL одного тестового плагина с assembly
versions1.0.0.0/1.1.0.0. Они намеренно не входят в пользовательский bundled publish.
`Program.cs` загружает DLL через настоящий PluginCatalog: исходная DLL продолжает
работать во время prepare, затем после stop/update/restart HTTP возвращает1.1.0.0,
explicit journal restore возвращает1.0.0.0; данные сохраняются. Disabled после
обновления не загружается, endpoint404. У fixture нет внешних БД/записей: решение
ConfirmDataCompatible при explicit restore относится только к этому известному scope.

Evidence: `artifacts/plugin-package-update/<id>/filesystem-result.json` и
`artifacts/plugin-update-host/<id>/result.json`. Никакой пользовательский package,
metadata, disabled, task/process или session не изменяется.

Эти тесты не доказывают успешность произвольной схемной миграции внешнего плагина,
запуска UAC с каждым сочетанием аргументов или восстановления после отключения
питания на каждом filesystem syscall. Journal и partial-swap seam проверяют
достижимое файловое восстановление без удаления обеих копий.

После штатного обычного update — read-only regression уже установленного viewer:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/SessionManagerSmoke/installed-browser.mjs http://127.0.0.1:5207 artifacts/plugin-update-session-viewer-installed'
```

Viewer не менялся; это не тест новой UI-фичи, генерация нового image-концепта не нужна.
# Регрессия разрешения SHA-команды (ITR-008)

`hash-command-scope.ps1` запускается отдельным Windows PowerShell5.1 через
invoke-verify. Только owned filesystem fixture, без загрузки DLL/UI или живых
установок. Недоступность unqualified Get-FileHash инъецируется в этом процессе;
настоящая module-qualified Utility, SHA256 и managed-file comparisons не заменены.
Проверяются Prepared-only, preservation ownership/data/disabled и SHA mismatch.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginPackageUpdateSmoke/hash-command-scope.ps1 -Output artifacts/plugin-package-update/hash-scope-<unique>'
```

`-ExpectLegacyFailure` — только historical red-check на коде до исправления.
Тест не доказывает первопричину конкретной автозагрузки PowerShell; фактический
полный updater проверяется отдельно штатной командой с явным согласованием.

Actual npm-entry regression сохраняет inherited PSModulePath (который может
указывать на несовместимую Utility из PS7 при запуске Windows PowerShell5.1):

```powershell
npm.cmd exec --call "powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginPackageUpdateSmoke/hash-command-npm.ps1 -SessionId <свой-ID> -Output artifacts/plugin-package-update/npm-hash-<unique>"
```

Этот entry сам вызывает invoke-verify; не запускать внутри другого wrapper.
New-TodoGraphPluginUpdate загружает native Utility manifest из `$PSHOME`, затем
проверяет доступность qualified команды до snapshots. Module metadata без тестов/
side effects: `npm.cmd exec --call "powershell.exe -NoProfile -File tests/PluginPackageUpdateSmoke/hash-command-environment.ps1"`, затем тот же вызов с `-Native`.
