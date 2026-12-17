# Проверка wishes

Все команды запускаются из корня worktree через общий wrapper с ID своей сессии.
Собранный пакет и installed каталог не взаимозаменяемы.

## Private host

```powershell
powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$env:WISHES_BROWSER="1"; dotnet run --project tests/WishesPluginSmoke -c Release -- "<готовый-пакет/wishes>"'
```

Проверяет actual isolated plugin/private HTTP, публичный CLI очереди в собственном
Git fixture, caller-bound SessionManagement bridge с контролируемым root service,
общий budget4/16, ошибки и независимость загрузки. Нативные сессии не создаются;
toggle ownership/disabled выполняется только в own fixture. Browser — видимый Google
Chrome, `--start-maximized`, `viewport:null`. Evidence: `artifacts/wishes-plugin/<id>`.

## Установленное приложение

```powershell
powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WishesPluginSmoke/installed.mjs artifacts/wishes-installed-my-run 1.0.2'
```

Output должен быть новым. При необходимости задайте `PLAYWRIGHT_MODULE` путём к
локальному `playwright/index.mjs`; иначе используется существующий npm-cache этого
компьютера. Пакеты не устанавливаются скриптом. TodoGraph должен работать на5207;
проверяется проект TodoGraph `58fdc758-a4ff-41f7-b9c0-dae4ed019fc1` и точная версия.

Для проверки восстановления оригинала передайте `1.0.0` последним аргументом.
Runner сохранит известный перенос подписи фильтра в `filterLabelLines`, не объявляя
его исправленным; строгая регрессия одной строки обязательна для более новой версии.
Суффикс `--restore-only` ограничивает восстановительную UI-проверку проектом-владельцем:
foreign API проверяется, но отдельная навигация на чужой проект не повторяется;
`foreignUiDenied:null` в результате явно означает «не проверено этим запуском».

Сценарий открывает настоящий проект, находит видимую вкладку «Пожелания» и переходит
на неё обычной навигацией host. Проверяет очередь/dispatcher PID до и после, реальные
SessionManagement outcomes, задержанную строку без блокировки остальных, фильтр,
локальный повтор чтения, keyboard Enter, размер текста16/14/16px, подпись фильтра
в одну строку и отсутствие горизонтального overflow. Нет искусственного viewport,
resize или узкого прогона. Ошибка queue read эмулируется только interception этого
браузера; сервер, очередь и настройки не изменяются.

Вызовы с побочными эффектами блокируются; Start/Stop/build/создание задач/сессий и
ответы на decisions запрещены сценарием. Удалённые/незарегистрированные worktree
могут давать честную ошибку preview; это не подтверждение Idle и не повод восстанавливать
их ради PASS. Проверяется отказ owner API и UI для чужого проекта ServiceManagement.
Старые повреждённые названия отображаются без переименования владельцем-плагином.

`result.json` содержит фактические ответы/проверки. Ключевые PNG: `wishes-final.png`,
`wishes-history.png`, `wishes-read-error-retains-data.png`, `wishes-filter.png`.
При ошибке сохраняются `failure.png`/`failure.json`. Просмотрите PNG до отчёта:
наличие файла/assertions не заменяет визуальное саморевью.
Результат и диагностика сохраняют до64сетевых ошибок/status>=400 с pathname без
query; это свидетельства, а не утверждение, что вся сеть приложения обязана вернуть200.
Контролируемый read503, отказ preview удалённого worktree и независимые источники
различаются; отсутствие pageerror не выдаётся за отсутствие сетевых ошибок.

Не проверяются перезагрузка/login Windows и настоящий crash production dispatcher;
recovery проверяется отдельным owned `tests/wish-pool-task-smoke.ps1`.

## Локализация удержания поколения

`Program.cs <пакет> --reload=<mode>` использует тот же собственный private host,
одну fixture-задачу и контролируемый root SessionManagement, не production.
Режимы: `cold` без HTTP, `missing`404, `binding`400 до handler, `invalid`400 до CLI,
`queue` с реальным owner CLI и `session` с preview bridge. Публикационный callback
меняет только manifest-копию fixture на техническую1.0.99+; original пакет не меняется.
Host collection guard остаётся прежним.

Без `WISHES_REQUIRE_RELOAD` это диагностика: сохранённый Blocked — результат опыта,
не PASS исправления. Для регрессии, требующей успешного reload и6последовательных
collections после HTTP/CLI/preview:

```powershell
powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$env:WISHES_REQUIRE_RELOAD="1"; $env:WISHES_RELOAD_ROUNDS="6"; dotnet run --project tests/WishesPluginSmoke -c Release -- "<новый-пакет/wishes>" --reload=session'
```

`WISHES_RELOAD_ROUNDS`:1по умолчанию, максимум12. Каждая порция сохраняется сразу
в `reload-probe-<round>.json`, последний результат также в `reload-probe.json`.
Для old1.0.0: cold collect; любой первый запрос инициализирует endpoint binding и
удерживает ALC, включая404без вызова wishes handler. Candidate1.0.2 добавляет
обязательный explicit `[FromServices]` private DI: все5HTTP случаев и6последовательных
поколений прошли. Это A/B-локализация binding, не dump-доказательство конкретной GC-root
цепочки и не installed-проверка новой версии.
