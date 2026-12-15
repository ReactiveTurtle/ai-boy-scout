# Git задачи — совместимая точка запуска

Сохранённая legacy-привязка заменена фактическим Git-состоянием из workingDirectory процесса. Поэтому этот entry point теперь запускает `tests/TaskGitStatusSmoke`, а не проверяет старые поля WorktreePath/WorktreeBranch. Полный контракт, сценарии и evidence описаны в `tests/TaskGitStatusSmoke/README.md`.

Из корня репозитория:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/TaskGitBindingSmoke/browser.mjs }'
```

Запуск удерживает общую блокировку на UI build, dotnet build и весь изолированный Git/HTTP/visible Chrome smoke. Настоящие проекты/задачи не меняются; push не выполняется. Нужен существующий Playwright (см. новый README).

После полного обновления приложения — только чтение настоящего экземпляра:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'node tests/TaskGitBindingSmoke/browser.mjs --live'
```

Видимый Chrome максимизирован, viewport:null; узкое реальное окно — отдельный сценарий. Внешние browser-запросы и мутации пользовательского API запрещены. Проверяются реальные ветка/worktree/ahead/behind и локальный font face, а не наличие старых сохранённых полей. Исторические screenshots предыдущей панели остаются в `artifacts/task-git-binding/`; новые результаты — `artifacts/task-git-status/`.
