# Построчный Git-каталог

Из корня репозитория (PowerShell):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/WorktreeCatalogSmoke/Incremental'
```

Готовая DLL с её оригинальными shared binaries вместо source project:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/WorktreeCatalogSmoke/Incremental -p:PluginPackagePath=D:/Projects/boy-scout/artifacts/worktree-incremental-2.3.14-8a3c91/git-worktrees'
```

Fixture создаёт только собственные временные Git-репозитории в `artifacts/incremental-git-<uuid>`;
summary reader управляемый. Нет пользовательских Git-изменений, SM Start/Stop/build,
AInbox-ответов, fetch/push или установки executable пакетов.

Проверяет ранний список/результат при задержанной строке, active/queued, изоляцию ошибки,
last-good время, restart, отсутствие полных ReadAsync и максимум1 targeted read;
два проекта с конкурентными Observe, fairness inventory, stop/cancellation и освобождение
слота, добавление регистрации во время прохода и продолжение из durable snapshots.
Это не E2E установленного UI и не проверка фактического host summary implementation.
Реальный20с deadline, отказы дисковой записи/ACL и смена HEAD во время targeted read
этими fixture отдельно не моделируются.

`prepare-release.ps1 -Output <новый-каталог>` запускается под invoke-verify через pwsh:
готовит2.3.14 из чистого original2.3.13, проверяет source inputs, собирает только owner
против оригинальных shared DLL и выполняет fixture против готового пакета. Не устанавливает.

Для следующей версии baseline/Version задаются явно (defaults: original2.3.14→2.3.15).
`-UiOnly` требует неизменных backend source inputs, копирует исходные DLL/PDB/deps
побайтно и проверяет, что package delta содержит только plugin.json/ui/main.js;
backend fixture не повторяется и не выдаётся за новый PASS.

## Понятная проверка принятия удаления

Actual prepared bundle, isolated HTTP fixture, visible Chrome (не installed E2E):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WorktreeCatalogSmoke/admission-status-browser.mjs artifacts/admission-status-new-run artifacts/worktree-admission-2.3.15-8a3c91-r2/git-worktrees'
```

Output должен отсутствовать. Один исходный POST идёт только в тестовый HTTP сервер;
кнопка статуса вызывает существующий single-flight GET. Проверяются busy, gateway504,
missing/error, matching record, Enter/Space, reload и поздний ответ после навигации.
Нет реального удаления/ветки/ZIP/SM/AInbox. Скриншоты явно помечены fixture страницей.

Установленный TodoGraph/его реальный served asset, но ответы queue только в browser fixture:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WorktreeCatalogSmoke/admission-status-browser.mjs artifacts/admission-installed-new-run artifacts/worktree-admission-2.3.15-8a3c91-r2/git-worktrees --installed'
```

Проверяется SHA served JS против выбранного пакета. В этом отдельном Chrome profile
все queue-запросы направляются только тестовому localhost серверу; прочие API mutations
запрещены. Это проверка installed rendering/consumer flow, НЕ проверка реального удаления.
Reload/navigation/late-response отдельно покрывает изолированный режим без --installed.
