# Ошибка удаления worktree: локальный результат — wish17

Статус: **2.3.22 установлена, Running; native, browser fixture и installed read-only Chrome PASS**. Владелец — существующий
`git-worktrees`; host, публичный manifest API/SDK и сервис AInbox не меняются.

## Пользовательский путь

В исходной операции удаления показываются причина и действие восстановления:

- известный отказ до удаления и подтверждённый partial — «Повторить»;
- Unknown — «Проверить результат», без повторения прежней мутации;
- результат сверки — причина/проверенный снимок и применимые локальные действия;
- потеря незаархивированных данных требует отдельного явного подтверждения.

Повтор не снимает Git locks, не завершает процессы и не меняет права. Отсутствие
index.lock не доказывает прохождение остальных проверок. Поздний ответ или двойное
нажатие не создают второе удаление. Ошибка чтения/отсутствие подтверждения не являются
успехом и не разрешают слепую повторную передачу разрушительной команды.

## Сохраняемый workflow

Новые локальные ожидания имеют явный `localDecision`; `localRetry` по-прежнему
отличает исправимую ошибку от нового согласия на потерю данных. Старые JSON-записи
без нового marker не становятся локальными approvals при загрузке.

Исторические внешние решения удаления не публикуются, не отменяются, не отвечаются
и не применяются фоновым обработчиком удаления. UUID, Inbox IDs, receipts и
previousDecisions сохраняются. Явная локальная сверка Unknown сохраняет полную
предыдущую assessment-запись в истории и получает новый decision UUID. Ответ на
старый decision ID не относится к новой проверке. Исходная квитанция не меняется.

Известный partial повтор требует Completed исходной receipt и валидного результата
`removed/remaining`, сохранения адреса/identity/HEAD, ownership/disabled и idle.
Предыдущая mutation записывается в историю перед новой попыткой. Unknown продолжение
имеет новый связанный RequestId (`recoveryOf/continuedBy`) и один атомарно созданный
successor. Перед постановкой повторяется snapshot/receipt/identity-проверка; actual
execution снова проходит прежний host mutation admission и owner guards.

Очередь/worker остаются прежними: тяжёлые действия последовательны, новые фоновые
задачи/неограниченный fan-out не добавлены. История проверок и команд bounded;
переполнение требует сохранения/разбора истории, не её скрытой очистки.

Согласование: пользователь ответил «Да» на адресное предложение локального workflow
в сессии `ses_d77ce89f3ffeMpK7aj4YUNv1Nz`. Это не разрешение на push, ответы в AInbox,
чужие worktree или реальные SM-команды. Process-stop, ArchiveOnly/ZIP retention и
другие владельцы не мигрируются этим изменением.

## Повторение адресной проверки

Команды выполняются только через canonical `scripts/invoke-verify.ps1` с собственным
SessionId, из текущего worktree внутри защищённого Command. Пакеты — отдельные outputs,
не установленный каталог.

```powershell
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --local-removal-failures <git-worktrees-package> <mutation-owner-fixture-package>
node tests/WorktreeRemovalQueueSmoke/local-failure-browser.mjs <git-worktrees-package> <новый-output>
```

Native scenario использует свой private plugin host/SQLite/Git и не регистрирует
AInbox. Частичная ошибка воспроизводится Windows file sharing: ZIP читается, unlink
занятого файла запрещён. Legacy fixture seeding выполняется только при остановленном
собственном host. Пользовательские копии и SM не затрагиваются.

Browser scenario — явно обозначенный fixture настоящего bundle, **не скриншот
установленного приложения**. Все API перехватываются до сети; Chrome видимый,
maximized, `viewport:null`. Input desktop проверяется перед запуском: lock screen не
обходится. PNG и result.json сохраняются в выбранном новом output. Фактические
результаты и ограничения — ниже. Installed runner
`local-failure-installed.mjs <новый-output> <точный-установленный-пакет>` разрешает
только GET/HEAD/OPTIONS, не нажимает пользовательские retry/check/decision.

## Подтверждённые проверки source

Через canonical verify-wrapper, сессия `ses_d77ce89f3ffeMpK7aj4YUNv1Nz`:

- `artifacts/guarded-worktree-removal/54c5288ef77c4096a03953c32c59867e/local-failure-result.json`
  — PASS actual private package/host admission/SQLite/Git без зарегистрированного
  AInbox: pre-delete repair; неполный архив и отдельное local loss consent;
  архивный partial/повтор; dedup check/retry/decision; disabled; Unknown repair;
  legacy late reply/history; changed snapshot и одно новое guarded продолжение.
- `artifacts/guarded-worktree-removal/e869be1d4724499694ca9ca7405ad76d/lock-result.json`
  — PASS прежней native Git-lock regression: busy/changed/symlink/foreign/disabled/
  locked guards, exact original receipt/Unknown replay, один общий budget, отсутствие
  автоматического удаления после очистки, отдельный явный повтор только своей копии.
- `artifacts/wish17-browser-r3/result.json` — PASS actual bundle в видимом maximized
  Chrome, viewport:null, перехват всех API до сети. Local retry/Enter/busy/dedup;
  Unknown/Space/read-only assessment/локальный recheck; legacy history и local choice.
  Предыдущие PNG r1/r2 просмотрены: причина и действие читаются, дублирование причины
  устранено, repair не предлагает недоступное destructive-действие.

Проверенный draft `artifacts/wish17-draft-r5/git-worktrees` имеет прежний manifest
2.3.21 и **не устанавливался**. Release manifest2.3.22 меняет только version/releasedAt;
готовый release output и штатная установка фиксируются отдельно. При изменении
runtime-файлов повторить адресную native проверку. Сборка не заменяет installed proof.

## Исходный scoped Update был остановлен — история до восстановления

Готовый пакет — `artifacts/wish17-release-r2/git-worktrees`, версия2.3.22.
`preparation.json` подтверждает: manifest-контракт совпадает с exact original2.3.21
из wish18, кроме version/releasedAt; backend-файлы побайтно совпадают с native-verified
draft r5. Последнее изменение UI исправляет устаревшие обещания фоновой отмены
исторического обращения и подсказку о delivery gate.

Scoped Update `f8efccb4-53f2-4dba-aed9-c1fa649cd6a1` завершился **Failed**:
старая сборка удерживается в памяти, новая не загружена. Исходный Status подтвердил
`phase=Prepared`, `runtime=Blocked`, `version=2.3.21`. Host не перезапускался;
Recover, повторный Update и ручная замена файлов не выполнялись.

Журнал штатного updater:
`D:/Projects/boy-scout/artifacts/.todograph-plugin-updates/AB784D7C3CB60EF63837322216AE5B1AF9BEC04E796579094D29FC3F98F9BD34/git-worktrees/f8efccb453f24dbaaed9c1fa649cd6a1/update-state.json`.

Симптом пересекается с отдельным collection-investigation владельца
`ses_dc416b12affec6e12f77H1oCDK` и известным BSR-39fe55b1d57f8b9093edb93abed928c7;
общая первопричина этим прогоном не доказана. Его worktree/host lifecycle не менялись.
До нового адресного согласования либо результата владельца нельзя выполнять
Recover/restart/новый Update. При потере контекста сначала читать Status **исходного**
UUID, а не создавать новую операцию.

До согласованного восстановления installed runner не запускался: новый bundle не был установлен, runtime был заблокирован.
Пользовательские удаления/решения, restart persistence установленной новой версии,
полная регрессия ZIP retention/process-stop и screen reader не проверялись. Source
и fixture-скриншоты не выдаются за работающий установленный интерфейс2.3.22.

## Сохранение проверенного результата

Финальный actual-bundle browser прогон release2.3.22:
`artifacts/wish17-browser-release-r1/result.json` — PASS, `errors=[]`, реальные API
не вызываются. Проверено также отсутствие ложного обещания фоновой отмены старого
обращения при сохранённой historical cleanup error. Итоговые PNG просмотрены:
причина, «Повторить»/«Проверить результат» и история читаются; delivery gate нет.

Не зависящие от cleanup worktree пакет и свидетельства сохранены в
`%LOCALAPPDATA%/Temp/opencode/wish17-verified-ses_d77ce89f3ffeMpK7aj4YUNv1Nz`:

- `git-worktrees/` — точный пакет2.3.22; на момент первоначального сохранения ещё не
  установлен, затем установлен согласованным restart-repair;
- `preparation.json`, `preservation.json`, `update-operation-id.txt` — compatibility,
  bundle SHA256 и точный Failed/Prepared/Blocked update UUID;
- `native-local-failure-result.json`, `native-lock-result.json` — native evidence;
- `fixture/` — финальные PNG/desktop/result, не установленный UI. Профиль браузера
  не копировался. Исходные fixtures/повторяемые runners сохраняются в Git.

Принятие результата человеком и разрешение на Recover/restart не выводятся из fixture
PASS. Последующее адресное согласование и его исход — ниже.

## Согласованное восстановление и установленная версия

Человек отдельно ответил «Да» на Recover только операции
`f8efccb4-53f2-4dba-aed9-c1fa649cd6a1` и штатный restart-repair только
`git-worktrees2.3.21→2.3.22`, с предупреждением о краткой недоступности host UI/API
и потере текущего диагностического состояния удерживаемого поколения.
После ожидания executor slot canonical resume вернул ту же сессию в active.

Recover выполнен один раз: **Recovered / Abandoned**, без запуска DLL.
Два следующих отказа подготовки не останавливали host: прямой запуск скрипта в pwsh
не соответствовал документированному Windows powershell.exe runtime (автоконверсия
JSON releasedAt в DateTime), затем опечатка в пути пакета. Валидатор/пакет/guards не
менялись. Корректная команда через штатный Windows powershell.exe с проверенными
путями завершила restart repair. После потери клиентского вывода из-за перезапуска
сервера публикация **не повторялась**; исход сверён read-only по durable journal/API.

Confirmed journal:
`D:/Projects/boy-scout/artifacts/plugin-installation/03a97e9c61884a4fa14857edee7d0a91/update-state.json`.
В нём `Id=git-worktrees`, `PreviousVersion=2.3.21`, `Version=2.3.22`,
`State=Confirmed`, `ExecutionPossible=true`, global ownership/disabled=false сохранены,
`RestartRecoveredOperationId=f8efccb4-53f2-4dba-aed9-c1fa649cd6a1`.
InstallationHash: `e2c80febb3aea4fc45be1f42dbf902385aed45b7c92288d67f556b05fbaad5a1`.

Actual plugin catalog и исходный maintenance Status подтвердили **Running2.3.22**.
Исходная scoped receipt остаётся Recovered/Abandoned, а не переименовывается в
Succeeded: последующая установка имеет собственный Confirmed journal выше.
Реальных SM Start/Stop/build, удалений пользовательских worktree и ответов AInbox
для проверки не выполнялось. Installed read-only Chrome запущен отдельным runner;
его результат и финальный PNG ещё требуется подтвердить, Running не заменяет UI PASS.

## Итоговая installed проверка

`artifacts/wish17-installed-r1/result.json` — **PASS**, installed2.3.22,
`errors=[]`, `blockedWrites=[]`. SHA256 реально отдаваемого bundle совпал с точным
проверенным пакетом:
`3fae87f288782359500db4b3f0685b23a7d3fd46bf8e3018aaac9c1b42c312bb`.

В настоящем видимом maximized Chrome (`viewport:null`) открыты исходная очередь
удаления и подробности существующей Unknown операции
`62fca32c-d92b-4213-aeb1-e109c21754b3`. Доступна локальная «Проверить результат»,
delivery gate отсутствует; прежнее обращение AInbox1043733 и старые причины
показаны как сохранённая история. UUID/state/decision/Inbox IDs/continuedBy до и
после просмотра не изменились. Кнопки retry/check/decision пользовательской операции
не нажимались; все non-read API заблокированы до сети, реальных writes не было.

Просмотрены `installed-final.png` и `installed-original-history.png`: текущая операция
и её действие читаются, длинные подписи переносятся, основной блок помещается в
реальное окно; журнал очереди прокручивается без уменьшения текста. Это проверка
реального UI, не сгенерированный концепт. Генератор изображений не вызывался:
контракт доступного инструмента требует отдельной просьбы человека создать/изменить
изображение; новая UI-картинка в текущем поручении не запрашивалась.

Финальные PNG/desktop/result сохранены вне worktree в указанном выше каталоге
`wish17-verified-…/installed/`, вместе с `installed.json` и
`restart-repair-journal.json`. `preservation.json` остаётся исторической записью
неудачного первоначального scoped Update и не переписывается как успех.

Повторить только чтением (новый output, свой SessionId):

```powershell
& scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/WorktreeRemovalQueueSmoke/local-failure-installed.mjs artifacts/wish17-repeat-new "$env:LOCALAPPDATA/Temp/opencode/wish17-verified-ses_d77ce89f3ffeMpK7aj4YUNv1Nz/git-worktrees"'
```

Если установленная версия либо существующая операция уже изменилась, runner
останавливается, а не восстанавливает/удаляет пользовательские данные ради PASS.
Реальные destructive retries/Unknown продолжения проверены только на собственных
native fixtures; пользовательские копии, SM-команды и реальные решения AInbox не
использовались. Полная ZIP retention/process-stop регрессия и screen reader не
проверялись этой доработкой.
