# Поиск worktree без tools и серверные страницы доски

`Program.cs` компилирует production source tasks, не копию workflow. Capabilities
в этой проверке строгие fake: публичный каталог, SessionManagement/AInbox/profiles.
Проверяет no-tools instructions/context до отправки, explicit enqueue/replay,
foreign project, strict JSON и ID, отсутствие auto-link, каталог/CAS, lost create/
submit/reply/resolve ACK+restart, pinned chat/input/model, disabled/wait/defer/cancel,
один общий активный поиск/восемь ожидающих, backpressure и ранний результат.
Серверные страницы проверяются по всему snapshot:25/25/12, фильтр и поиск до paging,
полные счётчики, natural sort/лимиты/clamp. Не является live LLM/браузерным PASS.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/TasksSearchSmoke -- artifacts/tasks-plugin/search-repeat-<new-id>'
```

Actual isolated-host bridge/page HTTP/worker/restart/6collections дополнительно
проверяются `tests/TasksBoardSmoke` с prepared tasks и owned catalog fixture.
`SearchFixture.cs` не хранит callback delegates после RunAsync, проверяет переданные
инструкции/tools/model/input и не обращается к native provider напрямую.

Installed Chrome (только GET, AI/link не запускаются):

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'automation'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/TasksBoardSmoke/paged-browser.mjs artifacts/tasks-plugin/paged-browser-repeat-<new-id>'
```

Visible maximized Google Chrome/viewport:null (штатный Playwright launch; ordinary
Chrome проверялся первым и отказал на connectOverCDP). PNG захватывается штатным CDP
Page.captureScreenshot (текущая поверхность, не изменение размеров) без ожидания
document.fonts.ready, на котором зависал прежний Playwright capture.
Результат/ошибка сохраняются отдельно; наличие PNG не заменяет визуальное саморевью.

`ui-intents.mjs` проверяет методы actual UI source с минимальным DOM-double (без
новой зависимости): known Start409 не становится вечным unknown, unknown replay
оставляет UUID, поздний scope не применяет ответ, проект спрашивается и при running
создании. Отдельно через invoke-verify; не visual/браузерный PASS.

Installed evidence0.1.17: `artifacts/tasks-plugin/paged-browser-036-7d3e61bf-02` —
real maximized visible Chrome,25/page/server filters+search/delayed+503recovery/
project/profile GET-only. `live-search-037-7d3e61bf-01` — один настоящий LLM run,
TRAVELLINE-35160→один кандидат, без auto-link/Git. Повторять live-search под новым
ID для того же pending запрещено: перед POST script сохраняет intent.json.
Финальную установленную версию/повтор после UI fixes см. ITR-036/037.

Финальный повтор после update0.1.18 (без нового поиска/привязки) может дополнительно
показать уже сохранённого кандидата настоящего run:

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'automation'
$env:TASKS_SEARCH_ISSUE = '1206367'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/TasksBoardSmoke/paged-browser.mjs artifacts/tasks-plugin/paged-browser-final-repeat-<new-id>'
```

Script: `D:\Projects\boy-scout\tests\TasksBoardSmoke\paged-browser.mjs`.
Known scoped CLI sharing violation/read false Rejected отслеживается BSR-000468:
для update0.1.18 последующий Status с исходным UUID и canonical journal подтвердили
Completed. Не повторять Update по одному exit1/Rejected без адресной сверки.

## Неблокирующий поиск (ITR-038)

`ui-intents.mjs` дополнительно проверяет закрытие формы после сохранения intent, но
до POST ACK, native nonmodal show, progress, сверку GET при потерянном ACK и защиту
более нового intent от позднего ACK. Page tests проверяют summary только видимых
задач без model/chat/context/candidate paths.

Сохраняемый браузерный сценарий:
`D:\Projects\boy-scout\tests\TasksBoardSmoke\nonblocking-browser.mjs`.
Видимый maximized Chrome, `viewport:null`; единственный Start POST и ответ defer
перехватываются локально, не отправляются серверу. Проверяются delayed ACK,
фильтр/страницы, remount/reload без второго POST, очередь/выполнение/inline решение
и немодальные детали результата. Исходный production поиск сравнивается до/после.
Это проверка установленного UI с контролируемым ответом, не новый live LLM/AInbox.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'automation'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/TasksBoardSmoke/nonblocking-browser.mjs artifacts/tasks-plugin/nonblocking-browser-repeat-<new-id>'
```

Для installed before/after сверки `installed-search-page.mjs` поддерживает явную
последнюю опцию `paged`: последовательно читает все mine/previous страницы через
owner API с проверкой единой revision/account/timestamps/counts и уникальности ID.
Это не fallback и не изменение UI на eager loading. Полный legacy monitor GET500
отдельно зарегистрирован как BSR-5714b06bb3c22b7904e01671668da83b.

Evidence0.1.19: installed pre/post `nonblocking-installed-038-7d3e61bf-03` PASS.
Chrome `nonblocking-browser-038-7d3e61bf-02` подтвердил основной фоновый сценарий
через inline WaitingDecision, running/decision PNG реально просмотрены; весь run
FAIL на ожидании навигации после defer. Повтор03 blocked до загрузки страницы,
normal01 — connectOverCDP timeout. Полный browser PASS, defer busy/result/reload
не заявляются; источник startup timeout не установлен. Скрипт теперь ожидает
адресный POST200 и состояние UI вместо implicit navigation barrier этой команды.

## Список и inline результат (ITR-039,0.1.20+)

Текущий сценарий — `D:\Projects\boy-scout\tests\TasksBoardSmoke\list-browser.mjs`.
Он заменяет исторический `nonblocking-browser.mjs` для немодального UI0.1.19.
На реальной установленной доске читает сохранённый результат TRAVELLINE-35326,
проверяет полноширинные строки, inline candidate/reason/Bind без profile/dialog,
отдельную inline форму нового поиска. Start/defer далее перехватываются локально:
delayed ACK/pages/remount/Queued-vs-Running/inline reply/busy/Completed/reload без
повторного Start. Production original сравнивается до/после; реальных AI/AInbox/
Link writes нет. Сохраняет request log, failure UI snapshot, PNG и result.json.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'automation'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/TasksBoardSmoke/list-browser.mjs artifacts/tasks-plugin/list-browser-repeat-<new-id>'
```

Для короткого read-only просмотра списка и реального кандидата без локальных POST
добавьте `--preview-only` после output. Новый output должен отсутствовать. Capture
ждёт конкретный локальный icon font через bounded fonts.check (не fonts.ready),
затем снимает реальную текущую поверхность CDP без изменения окна/viewport.
Full installed0.1.21 PASS — `artifacts/tasks-plugin/list-browser-039-7d3e61bf-03`.
Final healthy PNG, реально показанные и оценённые —
`artifacts/tasks-plugin/list-preview-039-7d3e61bf-01/jira-list-final.png` и
`artifacts/tasks-plugin/list-preview-039-7d3e61bf-01/jira-inline-final.png`.
Actual live AI/new real reply/Bind этим прогоном не проверялись: backend неизменён.
