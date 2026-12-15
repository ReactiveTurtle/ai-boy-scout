# Автоматический поиск MR (1.9.0)

Владелец — `gitlab-comments`. При открытии вкладки без привязки автоматически
ищется единственный открытый MR точной source-ветки и исходного remote-проекта.
Все внешние запросы — GET на настроенный сервер; автоматическая запись только
локальная (прежняя guarded привязка). Существующий MR и ручной ввод не заменяются.

Повтор из корня, стабильный уникальный SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'node scripts/build-plugin-ui.mjs artifacts/plugins-development --package src/Plugins/GitLabComments; if ($LASTEXITCODE -eq 0) { dotnet publish src/Plugins/GitLabComments/GitLabComments.Plugin.csproj -c Debug -o artifacts/plugins-development/gitlab-comments }; if ($LASTEXITCODE -eq 0) { Copy-Item src/Plugins/GitLabComments/plugin.json artifacts/plugins-development/gitlab-comments/plugin.json -Force; dotnet run --project tests/GitLabCommentsPluginSmoke -- --search --browser }'
```

Изолированные настоящие Git, DLL, HTTP и Chrome (видимый, start-maximized,
viewport:null; narrow меняет размер окна через CDP). Результаты, screenshots и
`search-targets.json` — в напечатанном `artifacts/gitlab-comments/<run>/`.
Проверки не изменяют пользовательские MR, репозитории или привязки.

Проверка установленной версии использует уже подключённый target из
`artifacts/gitlab-comments/installed/target.json`, выполняет реальный поиск GET
и открывает/закрывает ручную форму без сохранения:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'node tests/GitLabCommentsPluginSmoke/mr-search-installed.mjs'
```

Результаты — `artifacts/gitlab-comments/installed-search/`. Полный автоматический
путь подключения доказывает изолированный сценарий, не read-only installed check.
Поиск fork MR в другом target-проекте не поддержан: доступен ручной URL.

## Компактные сведения о MR (ITR-002)

UI-only компоновка: мягкое выделение, состояние и source→target видны без
настроек, сведения не повторяются внутри меню. Нового API и статусов нет.

Source-проверка заменяет **только** bundled UI уже включённого плагина в одной
Chrome-сессии; реальные HTTP API/проектные guards/данные остаются установленными.
POST/PUT/DELETE блокируются (кроме прежнего read-only line-sources соседнего viewer).
Closed/merged/locked, отсутствующий snapshot и длинные строки моделируются только
в браузерном ViewModel, без изменения MR/привязки/серверного состояния.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'node scripts/build-plugin-ui.mjs artifacts/plugin-ui --package src/Plugins/GitLabComments; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node tests/GitLabCommentsPluginSmoke/mr-summary-browser.mjs --source'

# После штатного deploy:todo-graph-ui:
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'node tests/GitLabCommentsPluginSmoke/mr-summary-browser.mjs'
```

Сценарий: `tests/GitLabCommentsPluginSmoke/mr-summary-browser.mjs`.
Артефакты: `artifacts/gitlab-comments/mr-summary-source/` и
`artifacts/gitlab-comments/mr-summary-installed/` (result.json, current.png,
wide/narrow/long screenshots). Chrome видимый, viewport:null, narrow — размер окна.
