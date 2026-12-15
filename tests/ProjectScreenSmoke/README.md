# Плагин «Проект» — ITR-098

## Адресный повтор готового пакета (после ITR-099)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/ProjectScreenSmoke/replay.ps1'
```

По умолчанию выбран уже собранный UI-only1.0.0 с тремя согласованными уточнениями:
`artifacts/project-screen/e57f34d8e2ef453aaa0f9778d0d4c0e0/packages/project-screen`.
Можно явно передать `-PackagePath` другого подтверждённого артефакта того же ID/version.
Нет package publisher/npm/host UI build или установки. Собирается только private
test fixture/SDK; существующие host assets и package fingerprint сохраняются.
Source/copy/scenario сверяются до/после, source artifact не изменяется.

В том же visible ordinary Chrome/context сначала выполняется простой HTTP-контроль
readiness с кликом и PNG, затем actual UI. Connect/первичный bootstrap budget60s
отделён от15s functional assertions/requests/captures. Нет GPU flags/авто-fallback;
`-AutomationChrome` по-прежнему только отдельный явный выбор режима.
При отказе network/page evidence отделяет простой контроль от app mount.

До запуска браузера `Program.cs` выполняет последовательный direct HTTP preflight
полного private fixture: plain readiness, project settings, actual slot catalogue,
HTML экрана, host JS entry и JS выбранного пакета. Последний сверяется по SHA256
с готовым candidate. Нет redirects/fallback;60s общий budget,15s на полный запрос.
`http-preflight.json` сохраняет этап/ответы/hash/time/исходную ошибку. При FAIL
браузер не создаётся; это не автоматический повтор и не изменение product API.

## Полная подготовка и проверка нового source

Из корня `D:/Projects/boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/ProjectScreenSmoke/run.ps1'
```

При необходимости передайте `-PlaywrightModule <существующий/index.mjs>` в run.ps1.
Runner проверяет наличие module до сборок; зависимости не устанавливаются.
Используются существующие esbuild/Sass/Lit. Вся цепочка model/controller → отдельный
package output → fresh host UI → actual host/Chrome проходит под одной блокировкой.
Runner сверяет fingerprint source/scenario до и после всей цепочки; изменение
файлов во время проверки делает результат неподтверждённым, а не новым baseline.
Артефакты и PNG — `artifacts/project-screen/<UUID>/`, готовый пакет — `packages/project-screen`.

`controller.mjs` проверяет независимые чтения, unknown против empty, поиск/фильтр,
last-good/time, receipt без оптимистического switch, double click, потерю ответа,
GET-восстановление без POST replay и поздние ответы после scope/dispose.

`Program.cs` подключает настоящий собранный UI-only пакет к actual PluginCatalog/
HTTP/project settings guard. Вместо Git/БД — только собственные synthetic repository/
project.tab и in-memory настройки двух fixture проектов. Browser кликает реальные
switch в пакете и штатный API fixture, не устанавливает ничего в рабочее приложение.
Публичный host endpoint не подменяется JSON-fixture при обычных действиях; failure/
delay/lost-response вводятся адресным перехватом браузера. Foreign package не импортируется.
Кнопка копирования пути проверяется с controlled clipboard API, чтобы не менять
буфер обмена пользователя. Native OS clipboard/его разрешения этим не проверяются.

Обычный установленный видимый Google Chrome с новым собственным профилем,
`--start-maximized`, `viewport:null`; narrow — реальные window bounds.
Для first-start Chrome явно выделено60s после наблюдаемого re-exec/port около20s;
request/assertion/screenshot deadlines15s не увеличены. Другие callers helper
сохраняют прежние20s. Нет автоматического повторного запуска или другого браузера.
После проверки ordinary startup допускается явный `-AutomationChrome`: тот же
установленный Google Chrome (`channel:chrome`, headless:false, start-maximized),
запущенный штатным Playwright launcher вместо connectOverCDP к ordinary process.
Это не fallback; режим выбирается в команде и сохраняется в browser-result.json.
Журнал этапов — browser-progress.json; исходная ошибка сохраняется до bounded DOM
диагностики. Screenshot снимается штатным page.screenshot с15s timeout (включая
font readiness), без raw fromSurface:false и viewport emulation. Close также bounded15s;
для automation режима chrome-runtime.json сохраняет явно заданный собственный
profile (launchPersistentContext), чтобы адресно убрать процесс при сбое. Нет
зависимости от Browser.getBrowserCommandLine/флага enable-automation. Parent deadline —5min.
Сохраняются PNG широкого/узкого списка, ошибки чтения и self-disable. В cleanup дренируются
handlers и закрывается только собственный Chrome через CDP lease.

Согласованные уточнения из единственного UI-концепта проверяются в том же сценарии:
badge text contrast >=4.5:1 для enabled/disabled, разделитель перед switch,
hover и настоящий Tab/focus-visible с подсветкой строки только во время взаимодействия.
Дополнительный PNG — `plugins-keyboard-focus.png`. Шкала шрифта и API не менялись.

Проверка не доказывает Git/реальный repository backend, durable host DB (они
проверяются своими suite), запуск приложения, установку/activation/cutover или
полный перенос прежних настроек в пакеты. Новый ID остаётся подготовленным,
но не установленным; для установки требуется отдельное явное решение пользователя.
