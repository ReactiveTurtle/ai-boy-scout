# Локальный повтор удаления и адресная очистка index.lock — wish9

## Владелец и границы

Владелец — существующий `git-worktrees`. Общий host/SDK, manifest API contract,
dependencies/exports и права агентов не расширяются. Установка только штатным
scoped updater после сверки текущего original package. Новые библиотеки не нужны:
применены прежние MutationJournal/owner guards, .NET и Windows file-handle API.

**Установлена `git-worktrees 2.3.20`** штатным scoped updater:
`9f5d3130-29fd-42bd-a59f-3f986d515a20`, Succeeded / Completed / Running.
Host и другие пакеты не перезапускались. По отдельному согласию пользователя в базу
включён85c8591 (уже установленная2.3.19 с retry внутри алерта), без отката этой правки.
Manifest-контракт полностью совпал с exact original2.3.19, кроме version/releasedAt.
API read-only подтвердил исходный removal50d7d8da-2824-4d45-ae96-0e0e71b4ed66,
decisionbd3653e3-475a-4d3b-a6d2-22013b8e6d17, AInbox1835208 и canRetry=true.
Actual lock GET вернул Unconfirmed, не ложное stale; очистка/удаление не запускались.

## Повтор

Отказ в подготовке **до первой destructive mutation** становится локальным `Deferred`
с `archive.localRetry/canRetry`, кнопками «Повторить»/«Отменить продолжение» и причиной.
Повтор использует существующий `.../removal-queue/{originalRequestId}/retry`:
новый UUID команды, прежний UUID удаления/режим/branch choice, targeted identity,
HEAD/branch/idle/ownership/disabled и повторный host admission при actual execution.
Двойная передача UUID только читает принятое состояние. Квитанция мутации под
исходным ID при предполагаемом pre-delete repair запрещает слепой повтор.

Известный partial Permanent сохраняет прежнюю проверку Completed receipt и history.
Unknown, неполная/повреждённая receipt, смена инкарнации/HEAD, ожидающий Stop и
неподтверждённая legacy delivery не обходятся. Согласие на потерю незаархивированных
данных по-прежнему отдельное; ordinary repair его не заменяет. ArchiveOnly/restore/
retention/recovery — не предмет этой правки.

Прежние decision UUID, AInbox IDs и причины сохраняются в `previousDecisions` и
доступны в «Подробностях предыдущей попытки». Обновление не отвечает за человека
и не продолжает pending legacy intent. Явный pre-delete retry не отвечает и не
закрывает прежний AInbox запрос; поздний ответ не меняет новую попытку. У известного
partial сохраняется прежний согласованный механизм адресной cancellation cleanup.

## Почему lock существует

Git создаёт index.lock при подготовке нового index, затем заменяет им index.
Файл может принадлежать живой операции либо остаться после сбоя. Возраст файла,
отсутствие открытого handle и доступность чтения **не доказывают stale**: наличие
lock само по себе используется Git как mutex. Человек отдельно подтверждает, что
Git завершён и файл остался после сбоя; это не автоматическое заключение backend.

## Проверка и очистка

У локального pre-delete repair есть «Проверить Git-lock», без сканирования процессов
или диска и без выполнения команд приложения. Проверяется только точный
`<confirmed selected admin>/index.lock`, не произвольный путь/общие refs locks.

- `Busy`: Windows sharing/lock violation, дождаться окончания Git и проверить снова.
- `Unconfirmed`: plain single-link файл эксклюзивно прочитан; stale не доказан.
- `Unsafe`: ссылка/каталог/несколько hardlinks — очистки в приложении нет.
- `Missing`: этот файл отсутствует; повтор удаления остаётся отдельной кнопкой.
- `Unavailable`: доступ/платформа/предел4МиБ не подтверждены — явная причина и повтор
  после восстановления, не ложное «блокировок нет».

Человек отмечает «Я проверил: Git завершён…», затем видит отдельное native
подтверждение точного пути/потери файла/риска индекса. После согласия backend входит
в прежний `IPluginWorktreeMutations` на весь actual callback, перепроверяет scope,
project root/common, регистрацию/identity/HEAD/branch/idle и исходный snapshot.
`CreateFileW` не следует final reparse point, exclusive handle запрещает конкурирующий
доступ, snapshot включает file ID/volume/timestamps/length/SHA256. Удаление выполняется
через `SetFileInformationByHandle` на **том же** handle, без path-delete fallback;
handle закрывается до Completed receipt. Права не повышаются, процессы не закрываются.
Это защита от stale intent/обычных замен, не sandbox против враждебной подмены
родительского дерева администратором во время операции.

Одна общая lane на GET/POST владельца:1active/0waiting; при заполнении явный отказ
с повтором. Host сохраняет собственные бюджеты/guard lifetime; cancellation не
освобождает native resource раньше завершения. Открытый неблокирующий файл не даёт
разрешения выполнить очистку без отдельного подтверждения человека.

Private owner endpoints под прежними host origin/ownership/disabled guards:

- `GET .../removal-queue/{id}/git-lock` — read-only диагностика/snapshot.
- `POST .../{id}/git-lock/clear`, `{requestId,snapshot,confirmGitStopped:true}`.
- `GET .../{id}/git-lock/receipts/{originalCommandId}` — исходная durable receipt.

Журнал отдельный от удаления worktree: `git-lock-repair/{removalIdN}/{commandIdN}`
под существующим project receipt root. Exact replay проверяет исходный payload и
только читает receipt; новый lock не удаляется. Unknown не повторяется. При потере
ответа UI сохраняет UUID/параметры в прежнем sessionStorage intent и предлагает
только GET исходной receipt, в том числе после reload. Missing/error не разрешает
слепой POST. Успех очистки **не ставит worktree в очередь**.

## Повторение проверок

Все команды через основной `scripts/invoke-verify.ps1` с одним собственным SessionId;
из worktree внутри Command использовать Set-Location на его точный путь.

```powershell
dotnet publish tests/IsolatedPluginRuntimeSmoke/Fixture/RuntimeFixture.csproj -c Release -p:FixturePluginId=mutation-owner -p:FixtureVersion=1.0.0 -p:MutationGuardExport=valid -o artifacts/my-new-owner
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --git-lock-repair <готовый-git-worktrees> artifacts/my-new-owner
node tests/WorktreeRemovalQueueSmoke/git-lock-browser.mjs <готовый-git-worktrees> artifacts/my-new-browser
```

Native suite создаёт свой Git repository/worktree/SQLite/private plugins и использует
настоящую host mutation policy. Проверяет Busy/changed/symlink/foreign/disabled/
worktree-locked refusals, exact receipt/Unknown replay, index unchanged, один общий
бюджет при delayed owner acquisition, отсутствие удаления worktree после clear,
явный последующий retry/сохранение ветки. Нет реальных SM/AInbox действий.

Browser runner использует настоящий собранный UI в видимом maximized Google Chrome,
`viewport:null`, перехватывает все API до сети. Проверяет local retry без AInbox,
Enter/Space/busy, отмену подтверждения, Busy/link recovery, reload после потери POST,
GET исходного UUID без второго POST, отсутствие автоматического retry. Это явно
помеченный **browser fixture**, не скриншот установленного TodoGraph.

Первые результаты: native PASS в `artifacts/guarded-worktree-removal/92798071200b4533ba0c57fd99bcab38`;
browser PASS — `artifacts/wish9-browser-r1`. PNG просмотрен: обнаружено неправильное
расположение checkbox из-за default SDK label grid; исправлено использованием
существующего owner `branch-delete-choice` layout. После коррекции нужен повтор.
Installed runner: `tests/WorktreeRemovalQueueSmoke/git-lock-installed.mjs <новый-output> <точный-пакет>`.
Он предварительно проверяет доступность Default input desktop, SHA256 установленного
bundle и версию; все non-read API requests блокируются до backend. Проверяет старый
request/AInbox ID, доступный прямой retry без delivery gate, реальную read-only
диагностику Git-lock через Enter, unchecked consent/disabled clear,14px кнопку,
доступность исходной причины и неизменность UUID/state. Никогда не отмечает за
пользователя завершение Git и не нажимает real clear/retry/cancel/decision/SM controls.

Первые installed прогоны остановились на ошибках runner: host innerText не включает
содержимое Lit shadow root; locator видел открытый и скрытый dialog. Исправлены
piercing text locator и `[open]`, assertions не удалены. Приложение от этого не менялось.

Restart, реальное удаление пользовательской копии/её lock, реальные AInbox decisions,
screen reader и полный legacy-partial suite не проверяются этой итерацией.

## Итоговая проверка2.3.20

- Installed read-only Chrome: `artifacts/wish9-installed-r3/result.json` — PASS,
  `blockedWrites=[]`, `errors=[]`, точный served bundle SHA256 совпал с r5 package.
  Скриншот `installed-final.png` просмотрен: все действия/checkbox/path/предупреждение
  и исходный AInbox ID читаются, controls не обрезаны. Проверка только в настоящем
  maximized окне/viewport:null; input desktop предварительно подтверждён как Default.
- Native final: `artifacts/guarded-worktree-removal/075a58abd00348cfbda864808ab7660c/lock-result.json`
  — PASS на actual private package/host admission/SQLite/Git.
- Browser fixture final: `artifacts/wish9-browser-r4/result.json` — PASS, без реальных
  API mutations. Native операции выполнялись только в собственных fixture worktree.
- ChatGPT image config/live provider/editing support — PASS; другие генераторы запрещены.

Перед штатным finish пакет/PNGs/JSON сохраняются вне удаляемого worktree:
`%LOCALAPPDATA%/Temp/opencode/wish9-verified-ses_d7d1a235effepYEH104r1PYVp5`.
`git-worktrees/` — exact original2.3.20 для следующего обновления; `installed/` —
реальные PNG/result/desktop, `fixture/` — явно обозначенные controlled состояния,
`native-lock-result.json` — native evidence. Browser profiles не копируются.

Повторить из основной копии с новым output и своим SessionId:

```powershell
& .\scripts\invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/WorktreeRemovalQueueSmoke/git-lock-installed.mjs artifacts/wish9-repeat-new "$env:LOCALAPPDATA/Temp/opencode/wish9-verified-ses_d7d1a235effepYEH104r1PYVp5/git-worktrees"'
```

Runner адресует прежнюю проблемную копию только чтением. Если человек уже завершил
её удаление/отменил намерение, прежние assertions закономерно требуют нового сценария;
он не восстанавливает папку и не создаёт повтор ради проверки.

## Завершающий UI-концепт

Через подтверждённый ChatGPT Images runtime `openai/gpt-image-2` выполнен один запрос
строго «Улучши UI», вход — настоящий `installed-final.png`. Концепт
`wish9-ui-concept.png` показан нативно, fallback/другие провайдеры не использовались.
Предложены, но **не применены без нового выбора человека**: одна строка трёх обычных
действий (меньше вертикального места) и копирование точного пути lock (ручная
диагностика без ошибок). Красная декоративная плашка, дополнительные рамки/тени и
попутное переоформление списка не переносятся. Проверки/согласия/доступность функций
должны сохраниться при любом дальнейшем UI изменении.

Exact package SHA256: `f070e34c41e941cc03763283b0dcf04c24c768e6ff94bb4504178a5936775139`.
Publisher journal: `9f5d3130-29fd-42bd-a59f-3f986d515a20`, phase Completed.
