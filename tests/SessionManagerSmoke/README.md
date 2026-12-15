# Проверка read-only плагина сессий

Команда сборки пакета и запуска HTTP/Chrome — в
`src/Plugins/Optional/SessionManager/README.md`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/SessionManagerSmoke -- --live'
```

Обычный smoke: настоящий PluginCatalog/DLL, HTTP и изолированная SQLite; native API
заменён явной фикстурой23 зарегистрированных и1 чужого чата. Проверяются пагинация,
ограниченный fan-out, ошибки, missing, неизвестный статус, неизвестный ChatId, Origin,
отсутствие create, restart и disabled. Пользовательская БД/пакеты не меняются.

`--browser`: сохранённый `tests/SessionManagerSmoke/browser.mjs`, видимый Google Chrome
start-maximized/viewport:null; narrow через размер настоящего окна, не viewport.
Проверяются list/history loading, no-fake-empty, error/recovery с прежними данными,
поиск, длинные подписи, происхождение входа/синтетических событий, safe text,
late-response guard, клавиатура и rem-типографика/overflow при100% и125%.
Empty-list/error/delay — явные browser display fixtures; обычный список/переписка —
настоящие HTTP к тестовому backend. Все browser API mutations запрещены.

`--live`: создаётся только одна собственная пустая native-сессия через SessionManagement,
читаются каталог и история через настоящий authenticated shared service; модель не
вызывается. В finally удаляется только созданная этим запуском native-сессия.
Регистрация остаётся в изолированной тестовой SQLite, пользовательская БД не меняется.
Это не проверка наполненной реальной истории или управления сессией.

Evidence печатается в stdout: `artifacts/session-manager/<run-id>/`.
Скриншоты финального checked run и результат фиксируются в ITR-002 задачи.

После отдельно разрешённой установки — read-only installed проверка реального пакета,
каталога и первой доступной истории (при пустом реестре новые чаты не создаются):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/SessionManagerSmoke/installed-browser.mjs http://127.0.0.1:5207 artifacts/session-manager-installed'
```

Installed screenshots могут содержать настоящие заголовки/текст; для разрешённого
image-концепта используется только скриншот изолированной фикстуры, не пользовательская история.
