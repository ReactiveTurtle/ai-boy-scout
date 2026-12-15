# Удаление шаблона процесса

Из корня репозитория, с установленным Playwright (передайте путь к его модулю):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId process-deletion-check-unique -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ProcessDeletionSmoke -- "C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright" }'
```

Smoke создаёт отдельную SQLite БД/HTTP host в `artifacts/process-deletion/<uuid>`, без фоновых агентов и внешних обращений. Проверяет миграцию, сохранность связанных таблиц, ответы DELETE, запрет новых запусков (legacy/tool-driven) и switch, продолжение существующего запуска. Затем запускает сохранённый браузерный сценарий в видимом развёрнутом Google Chrome с `viewport: null`.

Для проверки обновлённого локального приложения отдельно:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId process-deletion-check-unique -Command 'node tests/ProcessDeletionSmoke/browser.cjs "C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright" http://127.0.0.1:5207 artifacts/process-deletion-live'
```

Браузерный сценарий создаёт и мягко удаляет **только собственный одноразовый шаблон**, не создаёт задачи и не запускает агентов. Проверяет отмену, имитацию ошибки, сохранность черновика, retry и защиту повторного запроса, успех, отсутствие в каталоге после reload и защиту встроенного процесса. Скриншоты и вычисленные размеры текста сохраняются в указанном каталоге. Узкий экран не эмулируется.

## Контракт

- `DELETE /api/processes/{id}`: `204` при мягком удалении, `404` для неизвестного/уже удалённого ID, `409` для встроенного default.
- Исключённый из `GET /api/processes` шаблон не допускает новый start или выбор для switch по старому ID.
- Внутреннее чтение определения по ID, его версии, фидбек/ремонт и существующие снимки остаются доступными. Глобального EF query filter нет. Фоновые изменения определения не снимают флаг удаления.
- Восстановление/физическая очистка не входят в эту возможность.
