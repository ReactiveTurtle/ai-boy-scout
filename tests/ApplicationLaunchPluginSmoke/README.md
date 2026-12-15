# Common application launch backend smoke

Из корня репозитория, единая блокировка publish → native test:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet publish src/Plugins/Optional/ApplicationLaunch/ApplicationLaunch.Plugin.csproj -c Debug -o artifacts/application-launch-package; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ApplicationLaunchPluginSmoke }'
```

Тест не ссылается на implementation project пакета: PluginCatalog загружает настоящую
published DLL; SDK/shared identity проходят ту же границу, что и установленный пакет.
Создаются собственные Git main + linked detached worktree, проектные PS/Node fixture
и отдельный чужой HTTP listener. Проверяются start/context/env, принадлежность портов,
GET готовность, запрет чужого/необъявленного порта и redirect, timeout, неуспешный exit,
detached descendant после выхода shell, Stop/Dispose cleanup, запрет чужого worktree/
скрипта/папки/duplicate ports, project disable в SDK/API и global disable после restart.
В конце metadata связывает fixture package с одним проектом для проверки SDK scope.

`PackageScriptChecks.cs` добавляет собственный установленный fixture package с `.ps1`
и зависимостью на engine (никакой ServiceManagement/production установки). Проверяет
`SupportsPackageScripts`/новый метод и old-engine default NotSupported без legacy dispatch,
точные cwd/authoritative env, success/nonzero exit, unknown/source/absolute/traversal/ADS/
non-PS/missing/junction path denial, чужой проект/worktree, выключенные consumer/engine/
dependency, cancellation до старта. Реальные detached child/port проверяют Stop/Dispose и
закрытие Job при disposal host. Не обещает automatic cancellation уже возвращённого handle,
durable idempotency, браузер, разбор progress или выполнение реального Verify.

Контекст проекта и его preference store — управляемые host fixtures; Git reader,
DLL loader, Win32 Job/TCP enumeration, child processes и HTTP — настоящие. Это не
SQLite-проверка настроек (она отдельно в ProjectPluginsSmoke), не браузерный тест,
не реальная модель и не ServiceManagement/Docker. Пакет не устанавливается в
пользовательское приложение. Evidence: `artifacts/application-launch-plugin/<id>/result.json`.

Прежние потребители общей native реализации проверяются отдельно под invoke-verify:
`dotnet run --project tests/AgentApplicationLaunchSmoke` и
`dotnet run --project tests/StageAutomationSmoke`; solution build/test и
`dotnet run --project tests/ModuleArchitectureSmoke` проверяют shared/plugin границы.

Дополнительный AgentApplicationLaunchSmoke сейчас останавливается до native runtime
из-за старого parser `Start:` при действующей инструкции `Start (legacy profile):`
(BSR-000391); его PASS не заявляется и assertion не ослаблялся. Независимая regression
самого прежнего Windows runtime: `dotnet run --project tests/TaskApplicationSmoke --
D:/Projects/boy-scout/artifacts/application-native-regression` (scratch path должен
быть абсолютным). Это отдельное доказательство процессов/портов, не прохождения
agent-wire smoke.

## SDK1.1.0 и проверка установленной версии

Native package-script PASS: `artifacts/application-launch-plugin/32ab5ad8eb7c4830a9811d6047bcb8c3/`.
Down-level отказ, реальные PIDs/ports/exit и shutdown cleanup прошли. Workshop owner_rules
до работы/при recovery — `artifacts/plugin-workshop/security-8964744f2f044d1a93b5f581edfb43a8/`.
Launch-provider совместимость — `artifacts/launch-provider-contract/bb3dbf94fbcd4e9d9d77df30eadb9b54/`.
Solution build и296tests PASS; общая ModuleArchitectureSmoke не PASS из-за существующей
BSR-000433 (source safe-rebase вне modules.json). Guard не ослаблялся; пользователь
отдельно разрешил продолжить профильную выкладку с этим известным ограничением.

Только после отдельно разрешённой установки exact candidate/scope, read-only:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/ApplicationLaunchPluginSmoke/installed.mjs artifacts/application-launch-sdk-1.1.0-8c37a1 37db93da-0111-4b8f-ba22-db7b003d91bb 58fdc758-a4ff-41f7-b9c0-dae4ed019fc1'
```

Проверяются exact1.1.0/проектное владение ServiceManagement, hash approved package/host SDK,
`packageScriptsSupported:true`, HTTP403 для другого проекта и неизменность preferences.
Ни один script/Verify/production worktree этим installed helper не запускается;
runtime исполнения/очистки доказан отдельной native fixture выше. Evidence installed
helper — `artifacts/application-launch-plugin/installed-<timestamp>/result.json`.

Финальная разрешённая project-scoped установка/GET проверка — PASS:
`artifacts/application-launch-plugin/installed-1795615594719/`.
Approved package/host hashes, capability1.1.0 и чужой HTTP403 совпали; реальные
скрипты/Verify не запускались. Финальный read-only Chrome мастерской —
`artifacts/plugin-workshop/installed-native-1795615594880/`, wide/narrow и active-menu PASS.
