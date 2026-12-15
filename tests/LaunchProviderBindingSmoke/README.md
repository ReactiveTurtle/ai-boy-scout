# Durable launch-provider binding (backend slice)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/LaunchProviderBindingSmoke'
```

Windows-only operational proof: настоящая SQLite, миграция существующих project/
panel/preference rows, HTTP application endpoints и собственные Windows Job процессы.
Проверяет сохранение plugin ID/версии после реконструкции host и отказ старых
start/preset/handle/direct-runtime входов. Настройка включения, глобальный disabled
marker, отсутствие и повреждение manifest не очищают привязку. Отдельно проверяются
CAS/stale, чужая project ownership, запрет смены при живом экземпляре, неизменность
скриптов/presets и независимый запуск второго проекта. Ошибки binding storage/
повреждённое значение не интерпретируются как отсутствие привязки.

Два собственных пакета — manifest-only фикстуры: здесь проверяется отсутствие
fallback при доступности/недоступности пакета, а не исполнение новой DLL. Нет новой
реальной проектной DLL, подключения общего engine к старому runtime, пользовательского
выбора провайдера, запуска настоящего ServiceManagement или живой модели. Эти границы
не заменяются зелёным результатом теста. Основной TodoGraph и его привязки не меняются.

До появления provider bridge привязанный проект намеренно не может стартовать
старым механизмом. Запись существует только у fixture; продукт пока не публикует
mutation endpoint и не предлагает вводить произвольный plugin ID.

Evidence: `artifacts/launch-provider-binding/<id>/result.json`. Фикстуры/БД сохраняются
рядом; cleanup своих процессов выполняется через штатный Dispose/runtime shutdown.

Installed read-only проверка (каждая команда внутри `invoke-update.ps1`, который
сам получает lifecycle → build/test locks через `invoke-verify.ps1`; не оборачивать
скрипты вручную друг в друга):

1. Перед штатным update: `node tests/LaunchProviderBindingSmoke/installed.mjs --capture`.
2. После update: `node tests/LaunchProviderBindingSmoke/installed.mjs`.

Сравнивает project/profile version/task states до и после, проверяет API/Infrastructure
DLL SHA и использует поддерживаемый ProjectPluginsSmoke installed Chrome-сценарий.
Не запускает/останавливает реальные стенды, запрещает браузерные API writes; прерывается
при активном managed экземпляре. PNG/result сохраняются отдельно в
`artifacts/launch-provider-binding/installed/`. Нового selector UI этот backend-срез
не добавляет; браузер подтверждает только отсутствие регрессии существующих настроек.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<свой-id>' -Command 'node tests/LaunchProviderBindingSmoke/installed.mjs'
```

Команда только читает установленное приложение и удерживает штатные блокировки;
она не запускает update/publish/stop/start. Проверка должна дождаться владельца
lifecycle lock и удерживать её сама, а не только защищать build artifacts. Script требует оба session
environment markers и не маскирует недоступность API автоматическими retry/restart.
