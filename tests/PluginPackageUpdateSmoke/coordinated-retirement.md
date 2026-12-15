# Internal coordinated retirement — own fixtures only

Повтор:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/PluginPackageUpdateSmoke/coordinated-retirement.ps1 -Output artifacts/coordinated-retirement-<unique>'
```

Новый внешний output обязателен. Только свои filesystem fixtures; `fixture.dll`
содержит текст, ни одна DLL не загружается. Обозначение Exclusive в тестовом
окружении моделирует будущего caller, НЕ получает production deployment admission.
Проверяются сохранные originals/ownerdata/history,3faulted renames, dependent peer,
changedoriginal/data/disabled/backup и запрет rollback после durableExecutionPossible,
включая stale object из памяти вызывающего. Это не actual updater/IPC/startup fence
и не разрешение выполнить helpers вручную на установленном приложении.

Runtime admission проверяется отдельно:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/IsolatedPluginRuntimeSmoke/run-restart-admission.ps1 -Output artifacts/restart-admission-<unique>'
```

Actual private hosts,2ownedfixture DLL, временный powershell process. Отказ при
живом handle НЕ завершает этот PID; последующий exactStop относится только к
своему child. Pair/version/disabled, HTTP drain/oldrequest, cancel/UUID/payload/
subsetcancel и shutdown; ни одной команды Service Management.

Status внедрения — ITR-017/018/019 unified-service-management-launch. Наличие этих
двух внутренних seams не означает готовность CLI или публикацию host/SM.
