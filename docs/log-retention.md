# Ограничение журналов TodoGraph

Владелец — AppHost и background runner, не optional-плагин. Данные приложения,
БД/WAL, файлы плагинов и чужие сервисы не обслуживаются этим механизмом.

## Политика

- Background runner задаёт `TODOGRAPH_LOG_DIRECTORY` в собственном каталоге `logs`.
  Разрешается явный корневой junction установки; ссылки внутри logs не поддерживаются.
- Serilog пишет UTF-8 `host-yyyyMMdd[_NNN].log`: daily + size rotation, порог50MiB,
  максимум8файлов включая активный, retention14дней по библиотечной daily policy.
  Порог может превышаться на одно целое структурированное событие.
- `launcher.log` и `launcher.previous.log` захватывают только остаточный вывод до
  запуска managed logger и native ошибки: каждый не более50MiB, старые файлы
  удаляются при следующей записи. Совокупный обычный бюджет — около500MiB.
- Успешные EF Core SQL-команды имеют минимум Warning; ошибки не отключаются.
  Provider сохраняет стандартные `Logging:LogLevel` из appsettings.
- Foreground/CLI не включает файловый sink без явного env. Bootstrap и raw Console
  background host обслуживаются тем же logger, без второй копии в api.log.
- Retention срабатывает на startup/rolling/записи. Когда сервис выключен, отдельный
  scheduler не удаляет файлы. Срок не означает гарантированную14-дневную историю:
  count/size могут удалить её раньше. Это не hard realtime byte/age quota.

## Обслуживание

Обычная выкладка: `npm.cmd run update:todo-graph -- -SessionId <свой-id>`.
Исторический api.log автоматически не удаляется. Для его **отдельно разрешённого**
безвозвратного удаления без архива/хвоста:

```powershell
npm.cmd run update:todo-graph -- -SessionId <свой-id> -RemoveLegacyApiLog
```

Удаление выполняется под Exclusive update admission после готовности API/UI и
появления свежего host-файла. Только точный `logs/api.log`, через exclusive
DeleteOnClose handle: оставшийся writer блокирует удаление. Отказ не запускает
обрезание или альтернативный путь. Повторный запуск требует прежде проверить,
что именно не завершилось; флаг не включается в автоматические обновления.

При невозможности инициализировать каталог host не должен создавать новый
неограниченный файл: ранняя ошибка остаётся в ограниченном launcher capture.
При sink-error self-diagnostics идут туда же, дальнейшие file-events отключаются
до restart, чтобы сбой удаления архива не порождал бесконечные новые rolls.
Возможен незавершённый единичный roll, это не строгая filesystem quota.
Проверить права, свободное место и
отсутствие лишнего writer, затем повторить штатный запуск. Не отключать ротацию
или host/update guards для обхода ошибки.

## Повторная проверка

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <свой-id> -Command 'dotnet run --project tests/HostLogRetentionSmoke; if ($LASTEXITCODE -eq 0) { & ./tests/launcher-log-smoke.ps1 }'
```

Smoke использует приватные logs/DB/plugins/HTTP-port; production не перезапускает.
Проверяет size/count/age/restart, legacy preservation, UTF-8/Console, SQL filters,
actual HTTP host и actual startup failure, отказы удаления под writer и без замены.
Артефакты: `artifacts/log-maintenance/<UUID>`.

После выкладки обоих сервисов — read-only operational check
`scripts/check-installed-log-retention.ps1` также через invoke-verify.
Независимая политика AInbox описана в его `docs/log-retention.md`, а не реализована
в TodoGraph. Новый UI/инструменты агентов для этой внутренней функции не требуются.
