# Создание пользовательской сессии

## Общая host-проверка проекта/worktree

```powershell
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/UserSessionCreationSmoke -- --admission'
```

Без пакета, браузера, native-сессий, prompt и реальных journal/БД: настоящий
`UserChatContext`, scripted guards и собственные Git fixtures. Проверяются fresh linked
identity без status/diff/fetch/branch inventory, отсутствие кэша допуска, оба потребителя
(DevelopmentChat/SessionManager), прежний summary-путь main/unborn, dirty/detached,
missing/prunable/foreign/replaced/nonroot, disabled и смена repository/availability
во время чтения, cancellation и сохранность user files/index/config. Git trace и
result.json — `artifacts/user-chat-admission/<run-id>/`. Это не доказательство
повторной доставки или выполнения реальной сессии.

Из корня `D:\Projects\boy-scout`, под общей блокировкой (подставить уникальный SessionId):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/SessionManagerSmoke/build-package.ps1; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/UserSessionCreationSmoke -- --browser'
```

Это сохраняемый сценарий `tests/UserSessionCreationSmoke/browser.mjs`: настоящий plugin DLL,
HTTP и SQLite, изолированный host с проверочным native/AInbox. Google Chrome видимый,
`--start-maximized`, `viewport:null`; узкий экран — реальное изменение окна через CDP.
Нужен Playwright в `PLAYWRIGHT_MODULE` либо существующем локальном каталоге, указанном в скрипте.
Скриншоты и JSON результатов — `artifacts/user-session-create/<run-id>/`.

Без `--browser` — HTTP/SQLite проверки, включая повтор/concurrent/restart, неизменность ввода,
чужой worktree/метки, изменившуюся доступность, точный decisionId и AInbox retry/defer/cancel,
недоставку/восстановление, потерянный resolve. Модель и инструменты не запускаются.

Настоящий native-create отдельно:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/UserSessionCreationSmoke -- --live'
```

Требуется уже настроенный SessionManagement/OpenCode. Тест создаёт только собственную пустую
сессию с доступной моделью, намеренно теряет первый ответ и повторяет с тем же pinned ID.
Сверяет ID и время создания, provenance, пустую историю; удаляет только свой native fixture.
AInbox в этом тесте — fixture: реальную доставку Telegram он не подтверждает.
Проверки не устанавливают пакет в пользовательский TodoGraph и не отправляют prompt.

## После явно разрешённого обновления

`installed-browser.mjs` требует установленную общую 0.2.1 (или явный `--version=...`), находит **текущий репозиторий**
среди зарегистрированных проектов/worktree и создаёт **один реальный пустой пользовательский чат**.
Он остаётся в реестре; тест не удаляет пользовательские сессии. Prompt/stop не отправляются.
Повторный запуск создаст ещё один чат, поэтому исполнять только при соответствующем согласии.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/UserSessionCreationSmoke/installed-browser.mjs http://127.0.0.1:5207 artifacts/user-session-create-installed'
```

Изолированные repeat/error/restart проверки не подменяются этой проверкой happy path.

Для повторного **read-only** просмотра уже сохранённого `result.json` и пересъёмки без нового чата:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/UserSessionCreationSmoke/installed-browser.mjs http://127.0.0.1:5207 artifacts/user-session-create-installed-72f91 --capture'
```

Режим `--capture` восстанавливает только браузерный исходный RequestId из результата,
блокирует все HTTP writes и ждёт отдельную готовность проектов/worktree/моделей до снимка.

Проверка выбранной UI-правки ширины названия на0.2.1, **без создания нового чата**,
с отдельным каталогом снимков и исходным receipt0.2.0:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/UserSessionCreationSmoke/installed-browser.mjs http://127.0.0.1:5207 artifacts/user-session-create-title-width-installed-72f91 --capture --version=0.2.1 --receipt=artifacts/user-session-create-installed-72f91/result.json --title-layout'
```

Дополнительно проверяется, что название занимает всю строку, параметры ниже, а длинное
проверочное название полностью помещается на широком экране. Source browser проверяет4/2/1
компоновку в развёрнутом, среднем и узком настоящем окне; размер текста не уменьшается.
