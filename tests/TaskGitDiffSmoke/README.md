# Diff задачи против origin базы

Из корня репозитория:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskGitStatusSmoke -c Release -- --diff --browser }'
```

Используется общий реальный Git/SQLite/HTTP host `TaskGitStatusSmoke`: собственные seed/bare origin/worktree, без push и без изменений настоящих проектов. Добавленные файлы/коммиты принадлежат только уникальной fixture в `artifacts/task-git-status/<guid>/`.

Проверяются прямое сравнение с origin tip (не merge-base/main/HEAD), committed rename/delete/new, staged+unstaged, неиндексированные новые файлы, binary/empty/EOF/большие/non-UTF8, игнорируемые файлы, стабильность HEAD/index bytes/worktree и отсутствие внешнего diff driver. GET не делает fetch; явное обновление меняет старую origin базу на актуальную в локальном bare origin. Ошибка fetch не выдаёт старую базу за текущую, отсутствующая база не становится main, чужой репозиторий запрещён, >500 файлов не показываются как полный список.

Chrome видимый, start-maximized/viewport:null. В узком сценарии реальное окно явно уменьшается до 500 px через CDP. Основной поток UI→настоящий HTTP→Git; отдельно interception имитирует только ошибку origin и пустое presentation-состояние. Сценарий покрывает lazy загрузку Diff, седьмую вкладку, дерево с объединённым общим путём и иконками, фильтр/сброс/нет совпадений, сворачивание папок и карточек, ленту по пять файлов, навигацию и предыдущую порцию, old/new номера, safe escaping кода (без innerHTML), раскрытие всех950 строк (80→480→880→951), сохранение состояния между вкладками и перечитыванием, обновление из общей Git-панели, rename/binary/large/EOF состояния, перенос длинной русской строки и computed typography14/12px (17.5/15px при125%). Внешние browser-запросы запрещены. Используется уже установленный Playwright (настройка PLAYWRIGHT_MODULE, как в TaskGitStatusSmoke).

После штатного обновления приложения (для изменений только UI — `npm.cmd run deploy:todo-graph-ui -- -SessionId task-git-comments-73e4c9`):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'node tests/TaskGitDiffSmoke/browser.mjs --live'
```

По умолчанию http://127.0.0.1:5207 (TODOGRAPH_URL переопределяет). Настоящие mutating API requests блокируются: установленная проверка читает локальный origin-ref, открывает Diff, выбирает реальный текстовый файл, сверяет base SHA независимым git rev-parse и проверяет широкое/узкое окно/125%. Настоящий fetch пользователя не запускается. Evidence: `artifacts/task-git-diff/live/`; исходный сценарий — в уникальном каталоге Git fixture.

Ограничения продукта явны: 500 файлов, 2 МиБ совокупного текста, 256 КиБ на файл; бинарные файлы не преобразуются в текст, неподдерживаемая кодировка не заменяется мусорными символами. Лента начинается с пяти файлов и80 строк на файл, следующие файлы добавляются по пять, строки — по400. Выбор в дереве переносит начало читаемого участка к файлу; предыдущие файлы доступны отдельной кнопкой. При изменении файлов/HEAD/base во время чтения нужен новый снимок. Комментарии/rebase/worktree lifecycle не входят в этот шаг.

## Измерение загрузки

Read-only диагностика установленного приложения (без fetch, сохранения комментариев или изменений рабочих файлов):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <unique-session> -Command 'node tests/TaskGitDiffSmoke/loading-browser.mjs artifacts/task-git-diff/loading'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <unique-session> -Command 'node tests/TaskGitDiffSmoke/profile-git.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <unique-session> -Command 'dotnet run --project tests/TaskGitStatusSmoke -c Release -- --profile-diff'
```

`TODOGRAPH_URL` меняет URL приложения. `DIFF_TASK_PATH=/projects/<project>/tasks/<task>` выбирает задачу явно; иначе выбирается первая активная задача. C#-профиль без явного пути использует первый проект и первую активную задачу в нём. Для C#-профиля выбранная задача должна принадлежать первому проекту. Нужен доступный worktree с origin-базой. Браузерный замер запускает видимый развёрнутый Chrome, трижды измеряет API и открытие вкладки, пишет `timing.json` и screenshot в указанный каталог. Он сохраняет состояния ошибок API, включая ChangedDuringRead: их время не следует считать временем успешного показа кода. Исходный текст patches в диагностические JSON не включается.

Профиль Git пишет в `artifacts/task-git-diff/git-profile/timing.json`; C#-профиль текущего кода модуля — в `artifacts/task-git-diff/reader-profile/timing.json`. Эти профили измеряют последовательные read-only операции и не заменяют E2E-проверку интерфейса.

### Неизменный изолированный набор

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <unique-session> -Command 'dotnet run --project tests/TaskGitStatusSmoke -c Release -- --profile-diff-fixture'
```

Команда создаёт собственные repository/worktree в уникальном `artifacts/task-git-diff/fixture-*`, без upstream и push. Это 27 изменённых tracked-файлов (~100 КБ текста patch), без обращения к рабочим проектам или сети. Пять Ready-чтений сохраняются в `before.json`; проверяются неизменность версий и HEAD/index/файлов. Профиль приватных этапов использует reflection только в тесте, production API для этого не добавляется.

Для повторного измерения ровно того же набора установить `DIFF_PROFILE_FIXTURE` в выведенный абсолютный путь и `DIFF_PROFILE_LABEL=after` (допустимы before/after); повторно выполнить ту же команду. Существующий набор не редактируется. Сравнивать медианы totalMs/statusMs и snapshotSha256 с нормализованным capturedAt, а не только факт успешного запуска. Небольшой набор не моделирует стоимость обхода большого реального дерева.

Проверка сравнения (с тем же `DIFF_PROFILE_FIXTURE`): `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <unique-session> -Command 'node tests/TaskGitDiffSmoke/compare-profile.mjs'`. Она проверяет идентичность полных снимков/версий/Git-состояния и записывает медианы и процент ускорения в `comparison.json`; это локальный benchmark, не универсальный CI-порог производительности.
