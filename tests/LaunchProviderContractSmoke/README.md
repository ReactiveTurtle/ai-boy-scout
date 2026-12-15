# Project launch-provider SDK contract proof

## Раннее чтение Windows-владельца Docker nginx (ITR-050/051)

Из корня TodoGraph под `scripts/invoke-verify.ps1` со своим SessionId:

```powershell
dotnet run --project tests/LaunchProviderContractSmoke -- --nginx-owner-discovery
dotnet run --project tests/LaunchProviderContractSmoke -- --nginx-owner-image <prepared-service-management-launch-1.0.3>
```

Первый режим создаёт5собственных suspended PowerShell (ни один поток не исполняет
команду), повторяет original `StartTime → MainModule.FileName` и сравнивает с
kernel image query: воспроизводит недоступный MainModule (null или Win32
ERROR_PARTIAL_COPY299) до loader init. Это два различимых исхода старого API,
а не утверждение о null именно в suspended состоянии. Второй дополнительно
вызывает приватный image-reader **фактически собранного** явно указанного provider DLL
для тех же OS processes; проверяет правильный путь и отказ после завершения владельца.
Reflection здесь адресно проверяет приватный native read, не подменяет SDK/DI/runtime.
Оба режима завершают только созданные процессы по исходным handles, ждут очистку,
не создают Docker/SM/profile и сохраняют `artifacts/nginx-owner-image/<UUID>/discovery.json`.

Полный managed Docker regression — прежний `--component-runner <engine> <provider>`:
реальные private host/SDK/Windows Jobs/production scripts, own API/UI/nginx container,
routes/reload/503, обычный и immediate Stop нового поколения, manifests/cleanup.
Детерминированная image-проверка не заменяет этот native прогон и installed proof.

Из корня, под одной блокировкой publish → загруженная DLL → native proof:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet publish src/Plugins/Optional/ApplicationLaunch/ApplicationLaunch.Plugin.csproj -c Debug -o artifacts/application-launch-package; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish tests/LaunchProviderContractSmoke/FixturePlugin/LaunchProviderContract.Plugin.csproj -c Debug -o artifacts/launch-provider-contract-package; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LaunchProviderContractSmoke }'
```

Проверяются два настоящих published пакета через PluginCatalog: общий engine и
отдельная fixture DLL, ссылающаяся только на SDK/shared framework. Smoke не имеет
ProjectReference на их implementation. Это не переименованный старый runtime.

Настоящий `ApplicationProfileStore` сохраняет single-coordinator профиль с versioned
PS/Node scripts и composition, отдельно — legacy-профиль с двумя сервисами без
manual composition. Это два поддерживаемых контракта: StartComponents не сочетается
с несколькими service entries. Host adapter создаёт отдельный read-only request для
каждого сервиса. Проверяются source version/script/relative directory, canonical selection,
отделение от caller arrays, main/archive/foreign task/stale/unsaved ограничения.
Затем загруженный провайдер принимает только один coordinator и вызывает общий
engine в настоящем Git linked worktree с пробелами. В дочернем процессе проверяются
CWD, host project/owner/worktree, owner label и точные компоненты; returned SDK handle
читает PID/owned TCP, выполняет настоящий HTTP GET и останавливает свой Job.
Project scope/disable, engine dependency disable и отсутствие provider регистрации
после restart с выключенным engine также проверяются.

Fixture provider — явно тестовая политика, не исходники ServiceManagement. Project
context/settings — управляемые host fixtures; Git/loader/DLL/native process/HTTP
настоящие. Это ещё не host dispatcher по сохранённому binding, не проверка UI,
не новая agent capability и не перенос настоящего ServiceManagement. Snapshot сам
по себе не даёт разрешения и не обеспечивает idempotency/защиту от изменения profile
после capture; будущий runtime adapter обязан удерживать существующие admission и
version fences, scope/effective availability и единый registry.

Evidence: `artifacts/launch-provider-contract/<id>/result.json`. Собственные Git/
profile/scripts остаются рядом, Job закрывается через Stop/Dispose даже при ошибке.
Ничего не устанавливается в основной TodoGraph; реальные profiles/presets не меняются.

## Пакет внешнего проекта

Тот же harness принимает два явных аргумента: собранный provider package directory
и принадлежащий проекту JSON сценария. Открытие repository ничего не исполняет.
Сценарий задаёт manifest ID, компоненты/зависимости, начальный и дополнительные
принятые составы, отклоняемые selection/directory. DLL явно загружается только в
собственный fixture-host; команда не устанавливает её в основной TodoGraph.

`dotnet run --project tests/LaunchProviderContractSmoke -- <package-directory> <scenario.json>`
также запускается через `scripts/invoke-verify.ps1`. По умолчанию без аргументов
продолжается прежняя `launch-contract-proof` regression. Project-specific имена,
правила и ожидаемые составы остаются в repository владельца пакета, не в host/harness.

Для проверки конкретной подготовленной версии общего engine добавьте в конце
`--engine-package <prepared-engine-directory>`. Каталог копируется целиком, включая
nested UI assets из manifest1.2.0; default прежнего harness остаётся совместимым.
Нельзя подменять UI manifest или использовать DLL работающего процесса как новый
original installation package. Параметр нужен для own native proof фактической пары
engine/provider, не устанавливает их в пользовательский TodoGraph.
Несколько native запусков используют один собственный безопасный Node coordinator;
каждый завершается и освобождает порт до следующего. Выбор имени компонента в JSON
не запускает настоящий сервис с таким именем.

ITR-012 дополнительно выполняет native сценарии через host-consumer
`IApplicationLaunchProviders`, не только прямой callback SDK: каталог только actual
capability, чужой проект/disable/engine dependency/restart отказывают в host; возвращённый
handle сохраняет Stop/Dispose после disable. Собственный Node coordinator/owned HTTP
проверяет тот же контекст на обеих DLL, включая project-owned selections при явных
аргументах. Отдельная fixture без voluntary checks и DI lifecycle cases находятся в
`tests/LaunchProviderDispatchSmoke`. Runtime TodoGraph всё ещё не переключён.
