# Проверка ручного редактора графа

Из корня `C:\Users\denis.aktuganov\Desktop\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId graph-editing-manual-6f3d -Command 'dotnet run --project tests/ProcessGraphEditingSmoke -- http://127.0.0.1:5207'
```

Сценарий: `tests/ProcessGraphEditingSmoke/draft.cjs` (обычный запуск или `--draft`). Использует видимый Google Chrome (`--start-maximized`, `viewport: null`), затем меняет размер настоящего окна для узкой проверки. Playwright берётся из `%USERPROFILE%\.config\opencode\node_modules\playwright`; можно задать `PLAYWRIGHT_MODULE`.

Сервер теста использует настоящие ProcessEndpoints и отдельную SQLite в `artifacts/process-graph-editing/<id>/test.db`. UI загружается с указанного адреса, только его API-трафик направляется в тестовый сервер. Рабочие процессы и задачи не меняются. Без аргумента адреса сервер сам раздаёт последнюю собранную UI из `src/TodoGraph.Api/wwwroot`.

Проверяются несколько правок этапов/профиля/старта/структуры без auto-save, ввод прямо в карточке и у линии, явное открытие дополнительных настроек без sidebar, незаполненные поля и серверная ошибка формата, read-only validate, одна атомарная запись/версия и reload. Настоящий конфликт 409 и контролируемый 503 не теряют черновик. Проверяются отмена сброса и навигации, точные координаты, узкое окно, 16px и отсутствие обрезания полей. Старый сценарий per-card persistence заменён, не оставлен альтернативной проверкой.

`ValidationChecks.cs` перед браузером проверяет настоящий HTTP read-only API: valid 204, invalid/membership/foreign IDs 400, stale revision 409, missing 404. После каждого вызова определение и журнал совпадают с исходными.

## Стабильность координат при удалении связей

Сценарий: `C:\Users\denis.aktuganov\Desktop\boy-scout\tests\ProcessGraphEditingSmoke\positions.cjs`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId graph-positions-manual-6f3d -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ProcessGraphEditingSmoke -- --positions }'
```

После публикации UI повторить тот же сценарий на установленных файлах, не изменяя рабочие данные:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId graph-positions-manual-6f3d -Command 'dotnet run --project tests/ProcessGraphEditingSmoke -- --positions http://127.0.0.1:5207'
```

Настоящий HTTP/SQLite, видимый развёрнутый Chrome, без вызовов моделей/AInbox. Сравниваются полные карты `nodeId → {x,y}` и экранные координаты (не только наличие карточек), масштаб, отмена Delete, локальное удаление, общая запись и одна версия, reload. Удаляется единственная входящая связь узла завершения при сохранении другого маршрута у исходного этапа. Повтор проверяет ручные отрицательные координаты. Ошибка 503 и настоящий конфликт 409 покрываются `draft.cjs`. При заблокированном browser storage проверяется сохранность раскладки в памяти и предупреждение; долговременное сохранение в этом режиме не обещается.

`positions.json` и `positions-after-delete.png` сохраняются в каталоге тестовой БД; рабочий каталог печатает путь к evidence после успешной проверки.

## Установленный read-only validation API

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId graph-validation-manual-6f3d -Command 'node tests/ProcessGraphEditingSmoke/installed-validation.cjs; if ($LASTEXITCODE -eq 0) { node tests/ProcessGraphFlowSmoke/editing-probe.cjs --after }'
```

Первый скрипт читает сохранённый процесс установленного приложения, вызывает **только read-only** POST validate и сравнивает определение/журнал до и после. Второй открывает реальный редактор в видимом Chrome, не изменяя полей/старта и не выполняя ни одного API write. При конкурентной смене версии проверка останавливается, не пытается сохранять или восстанавливать данные.

Read-only проверка установленного приложения:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId graph-editing-manual-6f3d -Command 'node tests/ProcessGraphFlowSmoke/editing-probe.cjs --after'
```
