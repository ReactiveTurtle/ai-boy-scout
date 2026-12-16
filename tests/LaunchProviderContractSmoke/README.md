# Project launch-provider SDK contract proof

## Канонический mutation guard — ITR-040

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'pwsh -NoProfile -File tests/LaunchProviderContractSmoke/run-worktree-mutation.ps1 -LauncherScriptsDirectory C:/projects/service-management/.agents/skills/service-management-run/scripts'
```

Runner выполняет locked build tool library, публикует canonical verifier и вызывает
готовый exe. Только собственные Git/Node/native Windows fixtures: shared/exclusive
в разных процессах, отказ Start/rebuild до receipt, build/UI после выхода клиента,
смена LeaseRoot, terminal+cleanup digest, managed reference без переноса private
истории, pending после crash dispatch до spawn, stale после crash owner, malformed/
legacy/unconfirmed history, пределы256/64КиБ/4МиБ и cancellation/release без Stop.
В копии control fixture вставлена только пауза перед spawn; production hooks нет.
Mutation — удержанный scope/marker, не удаление worktree/ветки/ZIP. Результат:
`artifacts/canonical-worktree-mutation/<UUID>/evidence/result.json`.
Не доказывает интеграцию host SDK/реальное удаление/legacy retirement, не устанавливает
код и не запускает настоящий SM/БД/Docker. Новый guard API принадлежит canonical kit,
не TodoGraph; повторные старые успешные proofs до изменения source не нужны.

## Независимая пересборка canonical kit — ITR-035

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'pwsh -NoProfile -File tests/LaunchProviderContractSmoke/run-independent-build.ps1 -LauncherScriptsDirectory C:/projects/service-management/.agents/skills/service-management-run/scripts'
```

Проверяет library locked build/analyzers/whitespace, публикует канонический
`checks/verify-independent-build.cs` и вызывает готовый exe, не dotnet run Job.
Существующая NativeFixture создаёт только свой Git/Node checkout; source kit копируется
в evidence, откуда публикуется свой control в новый output. Это не установка кода.
Проверяются rebuild-ui/build-status, гибель caller при удержанной сборке, сохранность
UUID без replay, forced lint с прежним кэшем, конкурентный build lock, failed npm и
stale owner; не запускаются настоящие SM компоненты/сборки/БД/Docker.
Результат: `artifacts/independent-ui-build/<UUID>/evidence/result.json`.
Подключение существующей кнопки/legacy retirement/installed проверка — вне этого runner.

## Точка вызова независимого control — ITR-033

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'pwsh -NoProfile -File tests/LaunchProviderContractSmoke/run-independent-commands.ps1 -ProviderSourceDirectory C:/projects/service-management/.todograph/plugins/service-management-launch -LauncherScriptsDirectory C:/projects/service-management/.agents/skills/service-management-run/scripts -SdkDirectory <проверенный SDK output>'
```

Явные source paths, отдельные новые immutable outputs. Runner собирает проектный
пакет с analyzers/locked restore/format/UI/licenses, публикует канонический control,
существующий caller fixture и готовый verifier. Runtime запускается **напрямую exe**,
не через dotnet run с его Job. `LocalLaunchFixtureSource` подключает существующие
NativeFixture/NativeRun/JsonLines/ProcessImage из канонического комплекта только
при этой fixture-сборке; обычные harness modes не приобретают внешней зависимости.

Verifier использует actual private plugin HTTP/host command ticket/canonical CLI/
Windows supervisor/Job/IPC и только собственный linked Git/Node fixture. Проверяет
building ACK, по6collected generations при живом supervisor, graceful shutdown и
аварийный выход собственного backend, последующий HTTP-ready и новый backend с тем
же UUID/PID. Повтор Start UUID не повторяет build; чужой component Stop не останавливает
его; только exact Stop завершает. Raw HTTP/чужой проект/extra executable input
отклоняются, not-found не означает stopped. Cleanup адресует только свой fixture UUID.

Не устанавливает код, не меняет настоящие профили/attempts/AInbox и не выполняет
настоящие SM Start/Stop/build. Не доказывает ещё не подключённые UI-кнопки,
независимый rebuild-ui, retirement или installed host update. Результат/evidence:
`artifacts/independent-launch-command/<UUID>/evidence/result.json`.

## Общий membership для фоновых индикаторов — ITR-031

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'pwsh -NoProfile -File tests/LaunchProviderContractSmoke/run-shared-observations.ps1 -ProviderSourceDirectory C:/projects/service-management/.todograph/plugins/service-management-launch'
```

Путь — явно выбранный source package, не автоматический поиск/исполнение из открытого
репозитория. Runner собирает текущий SDK и пакет в новый `artifacts/shared-launch-observation/<UUID>`;
installed файлы не читает и не заменяет. Проверяет restore/locked restore/analyzers/
format/UI/licenses, затем actual private host/HTTP admission и native Git/IPC.
Собственный engine draft-пакета не объявляется готовой миграцией или installed proof.

Admission: один delayed membership read обслуживает несколько новых API-карточек;
прежний identity reader специально запрещён. Настоящий registry reader не читает
неподтверждённые пути и сохраняет last-good/time при ошибке. Проверяются disabled
во время ожидания SDK, retry/recovery, stale/future/foreign-root snapshots,64contexts
и overflow. Пять собственных IPC-владельцев с удерживаемыми ответами проверяют
не больше4registry readers и независимый GET/готового соседа. Stop ожидает readers.
После отрицательного membership тест отдельно подтверждает восстановление соседа
до регистрации slow owners: порядок ConcurrentDictionary не гарантирует, что ещё
не восстановленный сосед попадёт в первую четвёрку readers. Проверка готового
результата не должна зависеть от случайного порядка запуска операций.
Membership здесь controlled, native validation доказывает отдельный второй режим.

Native: два настоящих linked worktree, быстрый сосед ready до медленного IPC,
main/unregistered/project/disabled, last-good/error/recovery, публичный read/catalog
и6collected generations. Только собственные Git/JSON/pipe fixtures; настоящие
SM Start/Stop/build и реальные AInbox/удаления/профили не исполняются.

Повтор только runtime на уже проверенном пакете: `--observation-admission <package>`
и `--standalone-observations <package>` для `dotnet run --project tests/LaunchProviderContractSmoke`,
по-прежнему через invoke-verify. Сборку успешного unchanged пакета повторять не нужно.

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
