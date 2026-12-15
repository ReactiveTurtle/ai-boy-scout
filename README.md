# TodoGraph и Boy Scout

TodoGraph — локальное приложение управления разработкой на `http://127.0.0.1:5207`.
Boy Scout — самостоятельный общий плагин `boy-scout`: наблюдения, история,
проектный UI/API и фоновая read-only ИИ-проверка. Отдельного сайта на5187,
Firebase backend, собственного списка BST-задач и CLI-worker больше нет.

## Запуск и обновление

Нужны Git, Node.js (для legacy-экспорта проверен Node24), .NET10 SDK.
Установите зависимости корневого проекта и `src/TodoGraph.WebApp`.
Агентские сборки/тесты выполняются только через общий wrapper:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'dotnet build BoyScout.sln'
npm.cmd run update:todo-graph -- -SessionId '<свой-ID>'
```

Updater сам получает deployment→build/test locks, обновляет host и ждёт API/UI.
Он не пересобирает и не заменяет установленные плагины. Новый пакет устанавливается
только явным штатным действием; подготовка source/успешная сборка его не активируют.
Shared OpenCode service не запускается/не перезапускается обновлением TodoGraph.

## Boy Scout

- **Boy Scout** в меню TodoGraph и во вкладке проекта: поиск, полное наблюдение,
  статусы, заключения и сохранённая история.
- Фоновая проверка принадлежит плагину; сессии — SessionManagement, обращения —
  внешний AInbox. Она выключена до явного включения пользователем.
- ИИ не исправляет код, не меняет статус и не создаёт задачи автоматически.
- MCP сохраняет четыре прежних инструмента, но использует HTTP API владельца,
  без прямой SQLite, создания проектов по неизвестному пути и legacy fallback.
- Данные пакета — `<Plugins:DataDirectory>/boy-scout`, отдельно от заменяемого кода.

[Контракт пакета, HTTP/MCP, лимиты и миграция](src/Plugins/BoyScout/README.md).
[Сохраняемые проверки](tests/BoyScoutPluginSmoke/README.md).

Подготовка пакета не устанавливает его:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'npm.cmd run prepare:todo-graph-plugin -- -PluginId boy-scout -Output artifacts/prepared-NEW'
```

## Фактический перенос этой установки

Установлен `boy-scout`1.0.0; перенесены и серверно сверены519отчётов из27проектов
с сохранением BSR IDs, исходных текстов, дат, статусов и истории. Исходная
`%LOCALAPPDATA%/boy-scout-mcp/reports.db` оставлена для восстановления.
Полный экспорт и import-ledger: `%LOCALAPPDATA%/todo-graph-v2/boy-scout-migration-final-8f31c4`.
MCP переключён на API плагина; фоновая обработка оставлена выключенной.

**UI не проверен:** Chrome/CDP блокирует открытие тестовой страницы до приложения.
Пользователь явно согласовал серверный cutover с этим ограничением. Скриншот и
генерация UI-концепта недоступны; сборка/серверные тесты не выдаются за UI PASS.
[Точное состояние и свидетельства](.agent-work/tasks/boy-scout-plugin/index.md).

## Контракты TodoGraph

- [Плагины и установка](docs/todograph-plugins.md), [публичные API/UI slots](docs/plugin-discovery.md).
- [Isolated lifecycle](docs/isolated-plugin-runtime.md), [локальный maintenance](docs/plugin-local-maintenance.md).
- [Проектные AI-профили](docs/project-ai-profiles.md), [материалы задач](docs/task-materials-api.md).
- [Модульные границы](src/Modules/README.md), [мастерская](docs/plugin-workshop.md).

Прежний большой README сохранён в `docs/archive/pre-boy-scout-plugin-readme.md`
как исторический материал, не как инструкция запускать выведенное приложение.
