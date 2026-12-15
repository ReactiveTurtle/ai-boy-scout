# Проверка миграций TodoGraph без API

Запуск из корня репозитория через общую блокировку:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-b10316b4-context-8c47a1 -Command 'dotnet run --project tests/TodoGraphMigrationDriftSmoke'
```

При запуске из другой агентской сессии заменить SessionId на её собственный стабильный ID.

Проверяется:

- отсутствие расхождения актуальной EF-модели и snapshot;
- штатная миграция новой SQLite БД;
- upgrade с `20261111112921_AddVkInbox`, когда `process_runs.CompletedAt` ещё нет;
- сохранность ID, имени и статуса существующей задачи без выдуманного исторического времени;
- запись и чтение CompletedAt после открытия нового DbContext.

Используются только уникальные тестовые БД под `artifacts/migration-drift-*`, удаляемые после проверки. Живая БД не открывается, EF warnings не подавляются. Проект ссылается непосредственно на Infrastructure и не подтверждает сборку/работу API или доставку контекста агенту.
