# Диспетчер пожеланий: восстановление и наблюдение

## Владельцы и ограничения

`scripts/wishes.ps1` владеет общей очередью основной копии; `wish-pool.ps1` —
единственный диспетчер с реальной singleton-блокировкой. Планировщик Windows
запускает его независимо от TodoGraph. Проектный плагин `wishes`1.0.0 только читает
публичный CLI владельца и previews сессий через `SessionManagement` /
`IExternalChatSessions`; не читает очередь напрямую и не создаёт/продолжает чаты.
Выключение плагина не выключает диспетчер или исполнителей.

Автозапуск работает в интерактивной учётной записи пользователя, при входе и
периодически каждые две минуты. Требуются PowerShell7.5+, Git, установленный
OpenCode CLI и доступный сервис OpenCode. До входа пользователя выполнение не
обещается. `RestartOnFailure` дополняет периодический триггер: на проверенной
машине восстановление после crash подтвердилось именно через периодический запуск.
Не называть новую задачу в Планировщике доказательством уже работающего обработчика.

## Управление

Из основной копии (или со ссылкой `-RepositoryRoot` на неё):

```powershell
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Info
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Install
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Stop
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Start
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Remove
```

Имя `TodoGraph.WishPool.<hash-canonical-root>` стабильно для основной копии.
Stop/Remove сохраняют `pool.paused`, отключают scheduled task и ждут освобождения
реального lock. Они не завершают дерево процессов и не останавливают сессии.
Start — явное возобновление после освобождения прежнего lease; только он удаляет
маркеры паузы/остановки. Периодическое восстановление не снимает явную паузу.
Таймаут остановки означает необходимость повторной проверки, не permission на kill.

При передаче от ранее запущенного временного процесса: сначала Stop, затем
Install с `-NoStart`, затем Start. Дождаться свежего heartbeat, нового PID и
доказанного удержания lock. Сравнить IDs/статусы/сессии очереди до/после; назначенные
поручения повторно не создавать. Старое поведение WatchWish и его receipts не
мигрируются этой доработкой; восстановление не повторяет StartWish для active/waiting.

## Чтение состояния

```powershell
pwsh -NoProfile -File scripts/wishes.ps1 status -Json
pwsh -NoProfile -File scripts/wishes.ps1 status -Json -Limit 20 -Offset 0 -Status waiting
```

`wish-queue-status-v1` — UTF8 JSON независимо от Windows console codepage:
`observedAt`, `processor`, `supervision`/`supervisionError`, `counts`, `slots`,
`tasks`, `total`, `nextOffset`. Это проекция без описаний/секретов задач.
`list -Json` сохраняет прежний состав полей list; не передавать её секреты внешним
сервисам. Вызовы чтения не меняют durable-задачи. Queue snapshot снимается под
registry lock, а process/Task Scheduler читаются уже после его освобождения.

Running требует одновременно свежего heartbeat (не старше90секунд), занятого lock
и подходящего живого процесса. Старый PID/файл не доказывает работу. Ошибка доступа
к Планировщику — `supervisionError`, не «не установлен». Очередное наблюдение не
доказывает точной причины прошлой аварии.

## Плагин «Пожелания»

Исходники проекта: `.todograph/plugins/wishes`; `plugin.json` содержит стабильный
ID, `runtimeMode: isolated-v1`, project.tab и read-only `queue.status`. Обнаружение
manifest не разрешает исполнение. Устанавливать только явно выбранным штатным
путём с принадлежностью проекту-владельцу очереди.

UI показывает состояние диспетчера/автовосстановления, три слота и задачи.
«Назначено» — queue state, не доказательство выполнения native-сессии.
Сессии догружаются независимо, ошибка одной строки не скрывает остальные;
локальный повтор не отправляет prompt. Последний успешный список/время сохраняются
при ошибке обновления. Поллинг — раз в15секунд на открытой вкладке, без общего overlay.
Публичный backend owner budget: CLI1active/16waiting, cache3секунды/до32ключей;
previews4active/16waiting; UI — три ограниченных worker. Использованы готовые
`ConcurrencyLimiter` из framework и существующие Lit/Sass/UI-003; новых пакетов нет.

Подготовка собственного неизменяемого output (не установка):

```powershell
powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./.todograph/plugins/wishes/build.ps1 -ToolchainRoot D:/Projects/boy-scout -Output D:/Projects/boy-scout/artifacts/my-wishes-package/wishes'
```

ToolchainRoot — checkout TodoGraph с подготовленным UI toolchain. Output должен
быть новым и заканчиваться `/wishes`. Сохранить чистый пакет как original для
будущего scoped update. Installed output и source — разные каталоги.

## Повторяемые проверки

Через общий `invoke-verify.ps1` со своим неизменным SessionId:

```powershell
pwsh -NoProfile -File tests/wish-pool-status-smoke.ps1
pwsh -NoProfile -File tests/wish-pool-task-smoke.ps1
$env:WISHES_BROWSER='1'
dotnet run --project tests/WishesPluginSmoke -c Release -- '<готовый-пакет/wishes>'
```

Первые проверки используют собственные каталоги/задание Планировщика, реальный
dispatcher entry point и инертный crash fixture. Последняя — actual private
plugin host, настоящий CLI/Git в own fixture, caller-bound bridge с контролируемым
корневым SessionManagement service и видимый maximized Google Chrome (`viewport:null`).
`tests/WishesPluginSmoke/browser.mjs` сохраняет screenshot/ошибки/ответы/shadow DOM
при сбое. Результаты — `artifacts/wish-pool-status-proof`, `wish-pool-task-proof`,
`wishes-plugin/<id>/chrome`; реальные сессии не создаются и пользовательские worktree
не удаляются. Это не проверка установленного плагина или перезагрузки Windows.

На момент подготовки документа плагин проверен только в private fixture.
Установка нового ID штатным updater требует restart host. Совмещение нового пакета
с exact pair restart admission пока запрещено параметрами установщика; нельзя
обойти защиту managed ServiceManagement неадресным restart. Постоянную supervision
можно подключить отдельно, не останавливая TodoGraph; установку UI согласовать
после выбора безопасного продолжения перехода SM либо отдельной доработки updater.

## Локальное подключение supervision — 16Dec2026

Source checkpoint `010607e` сохранён и fast-forward интегрирован в чистую main.
Установлено задание `TodoGraph.WishPool.12FF4943075B` для `D:/Projects/boy-scout`:
graceful Stop временного dispatcher → Install -NoStart → явный Start.
Новый scheduled owner PID31836, свежий heartbeat, реальный lock, включённые
recovery policies и неизменность всех записей задач подтверждены.
Временный PID105892 завершился штатно; процессы сессий не останавливались,
TodoGraph не перезапускался, health до/после — ok.
Evidence основной копии: `artifacts/wishes-production-handoff/528a6a022f6b4f5f948d34f09636c523`.
Настоящая авария проверялась только на owned scheduled-task fixture, не production.
Перезагрузка Windows/повторный login не выполнялись.

Плагин **не установлен**. Private package `artifacts/wishes-package-r2/wishes`
и screenshots находятся в worktree `D:/Projects/boy-scout-wishes-supervision`;
итоговый private HTTP/Chrome proof — `artifacts/wishes-plugin/30b121a12da84243a228888e93f32cb9`.
Кириллица, независимая загрузка, local retry, сохранение last-good/time, пустой
фильтр, native keyboard activation и размеры16/14/16px проверены. Скриншоты
ключевых состояний просмотрены; установленный UI и реальные SessionManagement
previews этим fixture не доказаны. Не выдавать сохранённый пакет за публикацию.
