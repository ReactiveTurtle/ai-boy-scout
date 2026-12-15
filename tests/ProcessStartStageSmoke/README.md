# Независимый старт процесса

Основной сценарий: `tests/ProcessStartStageSmoke/browser.cjs`.
Из корня `C:\Users\denis.aktuganov\Desktop\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId start-stage-manual-6f3d -Command 'dotnet run --project tests/ProcessStartStageSmoke -- http://127.0.0.1:5207'
```

Видимый Google Chrome, `--start-maximized`, `viewport: null`. UI загружается с указанного адреса; его API направляется только в отдельный настоящий тестовый backend. Рабочие процессы и задачи не меняются. Без адреса тест сам раздаёт последнюю сборку из `src/TodoGraph.Api/wwwroot`.

Playwright по умолчанию: `%USERPROFILE%\.config\opencode\node_modules\playwright`; альтернативный путь — переменная `PLAYWRIGHT_MODULE`.

Проверяются domain/source/snapshot, настоящие миграции SQLite, начальный и повторный author request, контракты feedback agents, назначение старта без перестановки и неявного сохранения черновиков, другой блок, старые/новые запуски, модель снимка, защита удаления, история и восстановление.
Артефакты и отдельная SQLite: `artifacts/process-start-stage/<id>/`.

Безопасный preflight миграции на копии рабочей БД (саму рабочую БД открывает read-only):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId start-stage-manual-6f3d -Command 'dotnet run --project tests/ProcessStartStageSmoke -- --preflight-live'
```

По умолчанию БД — `%LOCALAPPDATA%\todo-graph-v2\todo-graph.db`, альтернативный путь — `TODO_GRAPH_DB`. Backup и мигрированная копия остаются в каталоге артефактов; сверяются значения всех прежних столбцов всех прежних таблиц, кроме служебной истории миграций.
