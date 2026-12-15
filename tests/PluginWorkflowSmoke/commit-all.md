# ИИ-коммит всех изменений worktree

Все мутации — только свежие репозитории внутри `artifacts/plugin-workflow/<id>`.
Установленные пользовательские репозитории не stage/commit. Запуск из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId 'git-commit-all-recheck-<unique>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkflowSmoke -- --commit-all-only --browser }'
```

Без `--browser` выполняются направленные native Git/HTTP проверки с управляемым
автором сообщения. С `--browser` дополнительно открывается **видимый Google Chrome**,
`--start-maximized`, `viewport: null`; узкое окно — отдельный responsive-сценарий.
Скрипт: `tests/PluginWorkflowSmoke/commit-all-browser.mjs`, запускается harness с
адресом временного HTTP host, projectId, worktree и каталогом evidence.

Проверяется: staged+unstaged одного файла, новый файл, удаление, ignored, именно
окончательный diff для ИИ, настоящий pre-commit hook с подготовленным index,
правильный tree/parent/index, exact replay и отказ смены аргументов, пустой коммит,
stale content, изменение во время ответа, unstaged-only без ручного stage,
отказы hook/signing/model без fallback/повторного input. Native wire дополнительно
проверяет оба контракта до input/recovery и отсутствие tools/повышения прав.
Chrome: одна кнопка без ручного сообщения, один POST `/commit-all`, spinner/aria-busy/
reduced-motion, wide/narrow/125%, чистое состояние после коммита.

Реальная модель (платный вызов текущей выбранной модели OpenCode, без подмены):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId 'git-commit-all-recheck-<unique>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --commit-all-real'
```

Этот режим проверяет настоящий production adapter через `/commit-all` и native Git,
но не ошибки управляемого провайдера/браузер. Полная прежняя регрессия плагинов:
`dotnet run --project tests/PluginWorkflowSmoke -- --browser` внутри той же блокировки.
Evidence — `commit-all-result.json`, `commit-all-browser-result.json`, PNG в каталоге,
который выводит harness. Успешная сборка не заменяет эти проверки.

Разработка/проверка пакета не устанавливает его в приложение. Полное штатное
обновление — только после отдельного разрешения на подключение; затем installed
read-only проверка без тестовых коммитов в пользовательских репозиториях.
