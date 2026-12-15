# Общая «Доска Jira»

## Исправление восстановления0.1.16 (ITR-033)

Строгий `--verify-resolution` использует actual production monitoring/store/HTTP
клиент и enum из active AInbox OpenAPI. Изменяющие запросы идут только in-memory
HTTP-handler fixture: preanswered retry/defer/cancel, pending без ответа, потерянный
resolve ACK после сохранения и повтор после восстановления локального store.
Проверяются outcome=applied, original reply не отправляется повторно, одно
подтверждение применения, сохранность наблюдений/firstSeen/statuses/receipts.
До patch этот regression упал на RetryRequested/422/Undelivered; после прошли5cases.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/TasksBoardSmoke/RecoveryProbe -- --verify-resolution artifacts/tasks-plugin/recovery-regression-repeat-<new-id>'
```

Evidence: `recovery-regression-033-7d3e61bf-after/result.json`, actual private
runtime/restart/6collections `recovery-runtime-033-7d3e61bf-01/result.json`.
Installed0.1.16: `prepared-033-7d3e61bf-01/tasks`, scoped Update
6377261f-6bed-4f82-9a7a-f4a7c7170d33 Completed/Running. Actual owner GET
`recovery-installed-033-7d3e61bf/after.json` PASS168tasks/new complete cycle,
167history/settings/colors/UI bytes/20managed SHA preserved. AInbox exact original
GET `recovery-address-033-7d3e61bf-01/result.json` PASS1183074 applied/old retry unchanged.

`installed-recovery.mjs before <new-dir>` проверяет original0.1.15/all managed SHA,
неизменность UI bytes в candidate и сохраняет owner baseline. `after <same-dir>`
только GET ожидает завершённый новый цикл (до180s), проверяет все прежние IDs/
firstSeen/links, настройки/цвета/historical source и managed SHA установленной0.1.16.
`RecoveryProbe --resolution-state <new-dir>` только GET проверяет applied исходного
1183074 и неизменный original retry timestamp. Агент не отправляет новый Reply/refresh.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/TasksBoardSmoke/installed-recovery.mjs after artifacts/tasks-plugin/recovery-installed-033-7d3e61bf; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TasksBoardSmoke/RecoveryProbe -- --resolution-state artifacts/tasks-plugin/recovery-address-repeat-<new-id> }'
```

`recovered-browser.mjs`: только GET installed board, отсутствие старой ошибки,
подтверждённый новый цикл и реальные строки, maximized Google Chrome/viewport:null,
без изменения UI/данных и без narrow/resize. PNG/result/failure фиксируются отдельно.
Прогон `recovery-browser-033-7d3e61bf-01/failure.json`: DOM подтвердил168total/
100visible/Problem=null/новый цикл/старое сообщение отсутствует, errors/forbidden=[].
Затем screenshot20s timeout на fonts. PNG не получен, полного browser/visual PASS нет.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/TasksBoardSmoke/recovered-browser.mjs artifacts/tasks-plugin/recovery-browser-repeat-<new-id>'
```

## Runtime и native guards

`Program.cs` запускает actual PluginCatalog/private HTTP/worker в собственных
каталогах: single/multiple/incomplete sources, сохранность оригиналов и local
tasks, прежние receipts/digests/AInbox address, native-project replay, disabled
project против общей доски, partial50-before51, общий API/worker gate, часовой
NextAt и ручной refresh, DPAPI, restart и6collections. Использует только локальную
Jira fixture; настоящие Jira/AInbox не вызываются.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/TasksBoardSmoke -- artifacts/tasks-plugin/prepared-030-7d3e61bf-03/tasks tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/board-runtime-repeat-<new-id>'
```

`ui-state.mjs`: actual classes с Lit doubles, one-time import/исходный адрес,
неизвестный результат не вызывает POST, native intent сохраняет project, lazy
выбор проекта только при Git-действии, поздний каталог не переходит в другой проект.
`tests/TasksPluginSmoke/setup-state.mjs` обновлён под общую доску; прежние source/
wizard/draft/late-response проверки сохранены. `monitor-recovery-state.mjs` и
`TasksWorktreeActionsSmoke/owner-ui-state.mjs` сохраняют прежние recovery guards.

`tests/TasksWorktreeActionsSmoke/Program.cs` адаптирован к global registry:
реальный Git creator/actual owners с fake planner, manual/Question/replay/CAS,
bound native tracking и foreign-project отказ, restart/6collections. Это не
настоящая AI-сессия и не browser submit.

Проверено: `board-runtime-030-7d3e61bf-03/result.json`,
`board-native-030-7d3e61bf-01/{result,owner-ui-result}.json`.
Native01 использовал prepared02;03 отличается только JS сохранением mounted
областей при переключении вкладок, backend побайтно тот же. Полная legacy
`TasksPluginSmoke/Program.cs` пока содержит старые project-Jira mutation ожидания;
она не запускалась/не объявляется PASS с0.1.15. Новая fixture не разрешает старые
проектные mutations ради её прохождения. Reader/source-диагностика не менялась.

## Установленный read-only сценарий

`installed-data-check.mjs before <new-output>` сохраняет через owner HTTP исходный
снимок0.1.14 без токена; `after <same-output>` проверяет167items/settings/statuses,
pending AInbox address, прежний исторический GET и unknown404, а также managed SHA
готового пакета03. Это не live Jira refresh/ответ человеку.

`installed.mjs <new-output> <native-project>` открывает installed UI в видимом
Chrome: общая доска без project API до Git-действия, имя/иконка меню и каталога,
три секции/draft, явный lazy project dialog, реальный owner component. Создание
binding и404→exact replay — явно browser-only transport fixtures, без server POST.
Actual worktree create/real Jira retry/settings save не выполняются. Только
настоящее maximized OS окно/viewport:null, без narrow/resize/headless.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/TasksBoardSmoke/installed.mjs artifacts/tasks-plugin/board-installed-repeat-<new-id> 37db93da-0111-4b8f-ba22-db7b003d91bb'
```

Output/результаты установленного прогона и фактический просмотр PNG фиксируются
в ITR-030/031, не предполагаются по наличию сценария.

## Диагностика остановленного восстановления (ITR-032)

`RecoveryProbe` — диагностический executable, не устанавливаемый пакет. Обычный
режим делает только owner GET текущего monitor/status и точный AInbox GET1183074
через existing consumer client/защищённый профиль. Не выдаёт новых ключей, не
читает БД, не отправляет Publish/Reply/Resolve/Cancel. Выводит поля этого обращения
и сравнение immutable payload; секрет не выводится.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/TasksBoardSmoke/RecoveryProbe -- artifacts/tasks-plugin/recovery-probe-repeat-<new-id>'
```

Исторический `--contract` (до исправления, source0.1.15) берёт enum ChoiceOutcome из runtime OpenAPI (один live GET) и запускает
production monitoring/client в собственной scratch области с in-memory HTTP-handler.
Handler никогда не обращается в сеть. Уже сохранённый fixture retry не требует нового
reply; wire RetryRequested отвергается schema fixture422 и воспроизводит неизменный
monitor revision/Undelivered. Это **подтверждение дефекта**, не PASS исправления.

На исправленном source этот режим больше не должен воспроизводить дефект;
для текущей регрессии используйте `--verify-resolution` выше, не ослабляйте ожидания.

Evidence: `recovery-probe-032-7d3e61bf-01/result.json` (live200/answered/retry,
payload matches) и `recovery-contract-032-7d3e61bf-01/result.json` (reproduced=true,
liveAInboxWrites0). Production fix/возобновление monitor этой проверкой не выполняются.
