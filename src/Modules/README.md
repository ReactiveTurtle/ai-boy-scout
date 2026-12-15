# Границы модулей

`TodoGraph` — уже существующий модуль целиком, а не общий host. Его Domain/Application/Infrastructure/API-проекты остаются компонентами одного модуля; API-компонент собирается в библиотеку `TodoGraph.Module`.

`SessionManagement` — равноправный независимый модуль: реестр собственных чатов, создание/чтение, native OpenCode transport/discovery/auth. Он не зависит от TodoGraph и не хранит модели задач/самоулучшения.

`GitWorkspaces` — независимый модуль Git-состояния, fetch базы, Diff, реестра подключений и создания новой branch/worktree пары от полного SHA. TodoGraph использует только `ModuleContracts.GitWorkspaces`; Git-процессы, собственные registry/creation context/таблицы/миграции находятся в модуле, композиция — в AppHost. Connected не доказывает создание. RecordedModuleCreation — только подтверждённая историческая квитанция, не право на текущий ref/path; Unconfirmed/Uncertain не повторяются автоматически. UI, agent consumer, rebase/switch/delete и resolver неопределённого исхода ещё не реализованы. Контракт и проверки: [docs/git-workspaces-module.md](../../docs/git-workspaces-module.md).

`Inbox` — независимое хранилище уведомлений, общая лента и API запросов/ответов. Собственные `InboxDbContext`/`inbox_module_migrations`; не знает реализаций TodoGraph/OpenCode. `IInboxFeedSource`, `IInboxRequestResponder` и `IInboxAccessRequests` в ModuleContracts задают границы адаптеров. TodoGraph поставляет свои состояния/вопросы и аудит ответов, SessionManagement — native policy evaluation. Уведомление не выполняет команды и не выдаёт права. API и проверки: [docs/inbox-module.md](../../docs/inbox-module.md).

`ModuleContracts` — общий контракт, без ссылок на реализации. `Common.Domain` — общая domain foundation. Модули могут ссылаться на общие контракты и свои компоненты, но **не друг на друга и не на host**.

`Common.Processes` — общий технический Win32 Job/TCP primitive, выделенный без
дублирования прежней реализации. Не содержит Project/Task/EF или проектных команд.
Его используют прежний runtime/StageAutomation и opt-in общий
[плагин запуска](../../docs/application-launch-plugin.md). Новый пакет не входит
в automatic bundled publish и пока не заменяет старые application UI/API.

`src/AppHost` — внешний composition root. Только он связывает TodoGraph, SessionManagement и Inbox через DI и публикует прежний executable `TodoGraph.Api.dll`/UI на прежнем URL.

Полная карта всех .NET source projects: `modules.json` (включая BoyScout). Новый проект требует явной классификации — исключить существующий TodoGraph из архитектурного теста нельзя.

## Архитектурная проверка

Из корня, с собственной уникальной SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId modules-manual-61b8 -Command 'dotnet build BoyScout.sln; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ModuleArchitectureSmoke }'
```

Проверяются ProjectReference (в том числе неиспользуемые) и AssemblyReference собранных DLL. Отрицательные fixtures проверяют peer isolation (включая Inbox), module → host и разрешённую внешнюю композицию.

## Сессии

Минимальный реестр `chats(ChatId, OpenCodeSessionId)` имеет собственный EF context и `session_module_migrations` в общей SQLite БД. Не включает роли/owners/retention и не присваивает себе старые/ручные чаты по названиям.

- `POST /api/chats`: title, абсолютный directory, необязательный parentChatId; ответ — внутренний ChatId и метаданные. Права нового пустого чата по умолчанию deny-all.
- `GET /api/chats/{chatId}`: метаданные только зарегистрированного чата.
- `GET /api/chats/{chatId}/messages?limit=30&cursor=…`: чтение, 1–100 сообщений на страницу.

Существующие TodoGraph wire-клиенты проходят через `ISessionTransport`/registered creation handler. Новый native ID записывается до успешного возврата ID вызывающему коду. Известный native ID сохраняется даже при отмене caller. Native create и SQLite не образуют общую транзакцию: crash/потеря ответа до получения native ID остаётся ограничением, не маскируется удалением или присвоением чатов по заголовку.

Старые поля сущностей пока содержат native session IDs ради совместимости действующих процессов. Массовый перевод этих ссылок на Guid ChatId и удаление чатов — отдельные следующие изменения; новый публичный API уже использует ChatId. Ранее имевшаяся legacy cleanup-логика этим шагом не расширяется.

Проверки: `tests/SessionModuleSmoke` (HTTP/SQLite/concurrency/restart/старый wire), `--live` (одно пустое зарегистрированное native соединение, без модели), `tests/AppHostSmoke` (реальный host на изолированной БД/порту, UI/API обоих модулей).

После штатного локального обновления `npm.cmd run update:todo-graph -- -SessionId <свой-ID>` доступна read-only проверка установленного реестра/API:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId modules-installed-61b8 -Command 'dotnet run --project tests/SessionModuleSmoke -- --deployed-read'
```

Она не создаёт чаты/задания, открывает установленную SQLite только для чтения и проверяет историю миграции, маршруты и имеющийся ChatId (если реестр не пуст). Режим рассчитан на стандартную локальную установку на 5207 с БД `%LOCALAPPDATA%/todo-graph-v2/todo-graph.db`.
