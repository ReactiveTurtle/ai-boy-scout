# Очередь задач в OpenCode — задача №11

## Установленная версия

OpenCode-плагин `boy-scout-wishes` **0.2.7** принадлежит этому репозиторию:
`opencode/plugins/wishes`. Пользователь выбрал **TUI**. В боковой области сессии
показаны назначенные и ожидающие задачи, команда `/wishes` открывает список и
подробности с разделителями, цветами состояний и выделением выбранной строки.
Клик по задаче или Enter открывает её существующую сессию без отправки prompt.
«Выполняется» показывается только после подтверждения native-состояния сессии.

Установленный immutable package:
`%LOCALAPPDATA%/boy-scout-opencode/wishes/0.2.7-f2d17353cd7de900`.
Fingerprint: `f2d17353cd7de90099727bde1ec59863f39605ee6172b6bc837dae103b2a0933`.
После установки production-исходники не менялись; повторная установка не нужна.

## Границы и безопасность

- Очередь, UUID, история и dispatcher остаются у `scripts/wishes.ps1` и
  `scripts/wish-pool.ps1`. Чтение — через `status -Json -Limit 20 -Offset N`.
  Плагин не создаёт вторую очередь и не отвечает/возобновляет задачи автоматически.
- Caller RPC location связывается с входным directory; общий Git common directory
  проверяется до чтения. Чужой проект получает отказ.
- Native preview проверяет сохранённый session ID и location, затем читает
  публичный API через `opencode api get`: нужных методов actual server-plugin
  context 2.2.7 нет. Credentials, provider files и БД не читаются.
- Общие process-wide lanes: Git 1 active/8 waiting, queue CLI 1/8/cache 5s,
  native preview 2/8/cache 10s; до 32 cache keys, single-flight и явный отказ
  с повтором при переполнении. Deadline subprocess/preview 20s, stdout до 2MiB.
  Последний lease отменяет работу; при reload разделяются lanes, не старые owners.
- TUI controller опрашивает только видимые contributions, сохраняет last-good
  результат при ошибке, ограничивает preview двумя workers и отбрасывает поздние
  ответы другого location. Компактный блок показывает до 3 assigned и 2 waiting.
- `review` 1–4 не исполняются и не previewed автоматически. Нет prompt/reply/
  create/resume/interrupt. Открытие сессии — только явное действие пользователя.

## Проверки и актуальный блокер

17 Dec 2026: **11 targeted tests PASS**, actual installed RPC 0.2.7 **PASS**:
binding/foreign refusal, сохранность очереди, native idle/последнее сообщение №9,
dispatcher Running с прежним PID31836. Результат:
`artifacts/opencode-wishes-rpc-final-r2/result.json`.

Ранее installed TUI 0.2.7 прошёл реальный сценарий в maximized native console:
клавиатура Down, mouse hover/open, фильтр, причина ожидания, переходы в сессии
№9/12 без новых сообщений, возврат в свою сессию, скрытие contributions на Home.
Исходный PASS сохранён в `artifacts/opencode-wishes-tui-r7/result.json`.

**Последний повтор не прошёл.** После изменения только screenshot helper повтор
останавливался на `compact-hover`. Новый owned client PID41384 открыл пустую
консоль с заголовком «Выбрать» и не ответил test driver. Screenshot:
`artifacts/opencode-wishes-tui-final/startup.png`. Причина не доказана; режим
выделения наблюдался, но его причинная связь с отсутствием ответа не установлена.
Сервис API отвечает; installed RPC и unit tests после этого прошли. Рестарт
сервиса/остановка чужих сессий не выполнялись. Последний прогон нельзя считать PASS.

Папка r7 содержит также frames/screenshots неудачных повторов: её старый
`result.json` не удостоверяет каждый текущий файл. Задача остаётся незавершённой
до воспроизводимого финального TUI-прогона. Test runner учитывает исходно открытую
панель и исключает совпадения с цитатами кода в левой части чата; эти последние
изменения ещё не подтверждены полным успешным UI-прогоном.

Копия evidence вне task worktree:
`C:/Users/denis.aktuganov/AppData/Local/boy-scout-opencode/evidence/wish-000011-0.2.7-20261217-checkpoint`.
В ней `tui-r7-mixed-attempts` содержит смешанные попытки (см. оговорку выше),
`tui-final-blocked` — последний неудачный запуск, `rpc-final-pass` — свежий RPC PASS.

## Воспроизведение

Все build/test/UI-проверки запускать через `scripts/invoke-verify.ps1` со своим
стабильным SessionId. Команды для `-Command`:

```powershell
npm.cmd --prefix opencode/plugins/wishes test
npm.cmd --prefix opencode/plugins/wishes run build
node tests/OpenCodeWishes/installed-rpc.mjs artifacts/opencode-wishes-my-rpc
pwsh -NoProfile -File tests/OpenCodeWishes/terminal.ps1 -Action Launch -StatePath artifacts/my-tui/client.json -ProofDirectory artifacts/my-tui
node tests/OpenCodeWishes/verify-tui.mjs artifacts/my-tui
pwsh -NoProfile -File tests/OpenCodeWishes/terminal.ps1 -Action Close -StatePath artifacts/my-tui/client.json
```

Live runner использует сохранённые сессии №9/12 и текущие строки 12/11/10/9;
после изменения очереди его fixtures нужно актуализировать. Он не создаёт задачи
и не отправляет prompt. Test-only driver включается лишь в owned client через
`OPENCODE_CLI_CONFIG_CONTENT` и `BOY_SCOUT_WISHES_TUI_PROOF`; обычный запуск
не должен их наследовать. Launch удаляет transient verify/update markers.
Оконные операции сверяют PID/start time/executable, foreground и maximized;
при потере foreground не вводят данные и не захватывают другое окно.
Черновик composer не очищается и не отправляется.

## Подключение и ограничения

Installer `scripts/install-opencode-wishes.mjs` создаёт собственный immutable
package и атомарно заменяет только свою точную запись глобального `opencode.jsonc`.
При несовпадении предыдущего packagePath или конкурентной правке config — отказ.
Повторная установка требует разрешённых границ; это не npm publish/TodoGraph updater.

Runtime npm dependencies отсутствуют, SDK предоставляется host. Build toolchain:
first-party MIT `@opencode/plugin` 2.2.7 и Vite 7.3.8. Runtime audit был 0;
transitive dev advisories SDK остаются, автоматический major upgrade не выполнялся.

OpenCode Web 2.2.7 в реально проверенном Chrome не загружает GUI contributions;
Desktop не проверен и не является выбранной поставкой. История с удалённым
worktree может иметь недоступный native preview; историю плагин не удаляет.

TodoGraph `wishes` 1.0.2 временно сохранён по согласованию. Отдельный штатный
uninstall не найден: existing retirement требует replacement TodoGraph plugin.
Отключение не выдаётся за удаление. Очередь и независимый dispatcher не меняются.
Push не выполнялся; `finish` задачи №11 пока не выполнялся.
