# Фактическое Git-состояние задачи

Запуск из корня репозитория, только через общую блокировку:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/LocalMaterialSymbolsSmoke/check.mjs; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskGitStatusSmoke -c Release -- --browser } }'
```

Сценарий создаёт только собственные Git-репозитории/SQLite/HTTP host в уникальном `artifacts/task-git-status/<guid>/`. `origin` — локальный disposable bare repository, заполняемый через fetch, без push. Настоящие пользовательские проекты и задачи не меняются. Артефакты сохраняются для исследования.

Проверки API на настоящем Git:
- workingDirectory текущего процесса при пустых legacy-полях задачи, фактическая ветка и зарегистрированный worktree;
- общая git-common-dir, отсутствие подмены чужим репозиторием или основным checkout проекта;
- динамическая origin база из ParentBranch, включая feature/... и уже заданные origin/.../refs/...; без скрытого main;
- GET не делает fetch; явный POST обновляет только origin базы; ahead/behind меняются с 2/0 на 2/1;
- HEAD, файлы, index, upstream, FETCH_HEAD и unrelated origin refs не меняются;
- честные отсутствующая база/ref/папка/Git, untracked/staged, detached HEAD, настоящий незавершённый rebase с конфликтами;
- ошибка fetch не скрывается следующим GET; дата последнего успеха сохранена, новый reader не выдумывает свежесть после рестарта;
- loopback/same-origin защита, project/task ownership, no-store.
- конкурентные чтения с явным refresh одного репозитория сохраняют согласованные branch/counts/clean-state; отмена вызывающего кода распространяется как cancellation.

Браузерный сценарий `tests/TaskGitStatusSmoke/browser.mjs` использует видимый Google Chrome (`--start-maximized`, `viewport: null`); узкий сценарий явно изменяет реальное окно через CDP до 500 px. Реальный UI вызывает настоящий HTTP/Git endpoint и выполняет один fetch локального bare origin. Отдельно HTTP interception проверяет только presentation edge cases: длинные русские ветки/пути, отсутствующая база, detached/conflicts/rebase, ошибка fetch/API и основной checkout. Проверяются все вкладки, раскрытие деталей, отсутствие обрезания/наложения/overflow, 14 px semantic typography и 17.5 px при 125%. Внешние browser-запросы запрещены; локальный шрифт проверяется по bytes/MIME/лицензии и фактическому custom-font glyph.

По умолчанию используется существующий Playwright из `%LOCALAPPDATA%/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs`; другой установленный путь можно передать в `PLAYWRIGHT_MODULE`. Пакеты автоматически не устанавливаются.

После полного штатного обновления API/UI — read-only проверка установленного экземпляра:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'node tests/TaskGitStatusSmoke/browser.mjs --live'
```

По умолчанию `http://127.0.0.1:5207` (переопределение `TODOGRAPH_URL`). Выбирается задача с зарегистрированным worktree; UI сравнивается с API и независимым read-only `git rev-parse --abbrev-ref HEAD` в её папке (включая detached HEAD). Отсутствующие база/ref/счётчики не принимаются за нули. Все mutating browser API requests запрещены: настоящий fetch в пользовательском origin не запускается. Evidence: `artifacts/task-git-status/live/`.

Реальная сетевая авторизация origin и будущие Diff/rebase/комментарии этой проверкой не подтверждаются.
