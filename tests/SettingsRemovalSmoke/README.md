# Удаление общего раздела «Настройки»

Проверка работающего TodoGraph в видимом Google Chrome: пункт `/settings`
отсутствует, отдельного маршрута или редиректа для `settings` нет,
старый адрес обрабатывается так же, как любой неизвестный URL. Общее правило
`** → ''` не меняется. Настройки проекта доступны
без ссылки на удалённый раздел, каталог плагинов открывается. Проверяются широкий
и узкий экран, отсутствие горизонтальной прокрутки, размеры текста меню,
отсутствие ошибок JavaScript и запросов к API удалённой страницы.
Записи API запрещены тестом; сохранённые настройки и плагины не изменяются.

Запуск из `D:\Projects\boy-scout` (используется уже установленный Playwright):

```powershell
$env:PLAYWRIGHT_MODULE = 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/31e32ef8478fbf80/node_modules/playwright/index.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId "settings-removal-manual-$PID" -Mode Shared -Command 'node tests/SettingsRemovalSmoke/installed.mjs'
```

В агентской сессии вместо ручной метки передавать её точный ID.
При другой установке Playwright указать фактический путь к `index.mjs`.
Необходим как минимум один существующий проект. Скриншоты и результат новой версии:
`artifacts/settings-removal/after-implementation/`; финальный кадр — `current.png`.
`--before` сохраняет исходный вид до изменения в отдельный каталог `before`.

## Историческая проверка удаления из навигации

Фактически проверено 03.12.2026 на локальной установке после штатного host UI
deploy без перезапуска API. Просмотрены широкий и узкий скриншоты: меню не содержит
удалённого пункта, оставшиеся элементы не обрезаны. Новые компоненты, зависимости
и расширения публичных контрактов не требуются. Агентские инструкции не меняются:
добавленных агентских операций нет. Backend API, сохранение настроек и полный
набор сценариев плагинов не проверялись и не менялись.

После уточнения удалён и явный redirect `settings`: тест проверяет отсутствие
отдельного route в исходниках и одинаковый runtime fallback для `/settings` и
неизвестного URL. Host UI повторно собран и опубликован 03.12.2026. Проверка
отсутствия route прошла, но повторный браузерный прогон остановился при первом
открытии приложения: `ERR_CONNECTION_REFUSED` на `http://127.0.0.1:5207/`.
Runtime-проверка последнего уточнения пока не подтверждена; прежний PASS относится
к первой версии удаления раздела, до удаления отдельного redirect.

Доставка выбранного `current.png` через AInbox заблокирована несовместимостью
работающего сервиса с `sessionId` (существующий BSR-000465). Адресная StatusOnly
проверка `settings-removal-dc4192-current` также не прошла из-за недоступности
settings/Credential Manager (BSR-000441). Повторная загрузка не выполнялась.

## Удаление реализации

Удалены 13 файлов страницы, её модели и клиентские методы, configuration endpoints
GitLab/VK/Telegram/materials, GitLab handler/DTO и production connection setup.
Сохранены данные, чтение GitLab user ID, ранее заданной политики архиватора и
токенов существующих подключений. Старые connection setup/HTTP adapters остались
исключительно в `tests/Fixtures/Legacy*` для трёх исторических transport smoke;
в сборку host они не входят. UI-настроек проектов и плагинов это не касается.

Source guard:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId "settings-removal-source-$PID" -Command 'node tests/SettingsRemovalSmoke/source.mjs'
```

`AppHostSmoke` проверяет на actual isolated host отсутствие старых backend types,
JSON settings GET и поддержанных PUT; общий SPA fallback для неизвестных GET
может вернуть HTML, это не endpoint настроек. `TaskMaterialsSmoke` проверяет
task-scoped API и чтение сохранённой политики без публичного settings writer.
Installed Chrome проверка дополнена read-only GET удалённых API; значения
настроек не читаются и не меняются. Текущий статус проверок и публикации:
`.agent-work/tasks/settings-removal/ITR-002-remove-settings-implementation.md`.

Независимая от миграций проверка сохранённых контрактов:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId "settings-removal-backend-$PID" -Command 'dotnet run --project tests/SettingsRemovalSmoke'
```

Она загружает свежую production-сборку, проверяет отсутствие удалённых типов,
чтение токенов с прежними DataProtection purposes и отказ при другом purpose,
чтение сохранённого срока архиватора и сохранность его файла. Не использует БД,
native session API или работающий host; не заменяет actual HTTP/Chrome проверки.

### Итог 03.12.2026

Source/assembly/credential/policy проверки, материалы задач, cleanup сессий,
сборка Telegram fixture и штатный полный host update прошли. Installed Chrome
на широком и узком экране — PASS; все четыре `/api/settings/*` GET вернули 404,
записей API и ошибок JavaScript нет. Финальные скриншоты просмотрены:
`artifacts/settings-removal/after-implementation/current.png` и
`projects-narrow.png`. Данные/подключения и настройки проектов/плагинов сохранены.

Полные legacy VK/replies и default AppHost suites не объявляются прошедшими:
BSR-000498 (obsolete feedback registrations), BSR-000499 (ожидание 404 вместо
намеренного retired review 410). BSR-000500 — отдельная ошибка module init в
Materials fixture; сам materials/archive smoke прошёл. Подробный evidence —
в указанной выше записи итерации.
