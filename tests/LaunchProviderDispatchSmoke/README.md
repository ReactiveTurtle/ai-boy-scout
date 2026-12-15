# Guarded host launch provider dispatch

## Отдельные действия компонентов (ITR-055)

Сохраняемый isolated replay без установки:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet publish tests/LaunchProviderDispatchSmoke/FixturePlugin/LaunchProviderDispatch.Plugin.csproj -c Debug -o artifacts/component-action-contract-repeat/provider; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LaunchProviderDispatchSmoke -- --component-actions artifacts/component-action-contract-repeat/provider }'
```

`ComponentActionDispatchChecks.cs` загружает actual published isolated DLL, проверяет
old-default unsupported, bounded declarations, точные component/action/contract,
ownership, прямые/транзитивные disabled, cancellation, изменившиеся availability и
actual private contract, snapshot копирование до await,0Start fallback и lease до
Dispose (scoped reload ждёт deadline, не останавливает handle). Cleanup после disable.
Fixture callback намеренно unchecked; handle не запускает native process.
Evidence `artifacts/component-action-contract/<UUID>/result.json` и scoped journals.
Это SDK/host proof, **не HTTP operation journal/UI/SM rebuild/native build proof**.
Исходный прогон02c863cc... PASS; последующие команды/evidence — task ITR-055.
Final action proof994170e2062a4ecc948fbefd638633b8 PASS; API build0warnings/0errors,
old-compatible managed runner e1a0aeb3e30c43e69913dda3de206a55 PASS (это regression
Start/Stop/Docker, не native build отдельного action). Публикации/нового UI нет.

## Исторический полный набор

Проверяет additive `IApplicationLaunchProviders` через настоящий PluginCatalog и
отдельно опубликованную DLL. Fixture provider намеренно **не проверяет** scope,
enablement или dependencies: отрицательные сценарии должны останавливаться в host
до callback. Handle этой fixture не запускает процессы и явно не считается native proof.
Настоящий native/HTTP proof — `LaunchProviderContractSmoke`, теперь также через host
dispatch, на generic fixture и на явно переданном внешнем project package/scenario.

Из корня TodoGraph только под штатной блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet publish tests/LaunchProviderDispatchSmoke/FixturePlugin/LaunchProviderDispatch.Plugin.csproj -c Debug -o artifacts/launch-provider-dispatch-package; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/LaunchProviderDispatchSmoke'
```

Проверяются: только actual capabilities в каталоге; проектная принадлежность до
activation/callback; прямые/транзитивные зависимости; invalid PluginId/renamed manifest;
duplicate/keyed registrations; обязательная declaration application-launch; default,
factory, transient, instance и прежний unkeyed SDK; invalid singleton lifetime;
отмена до и во время callback; сбой settings storage; повторное чтение availability
перед callback; scope жив до Dispose handle; Stop/Dispose доступны после disable;
ошибка/null callback освобождают scope; restart с отсутствующим, повреждённым или
глобально выключенным пакетом/зависимостью; отсутствующий installation directory.

Evidence: `artifacts/launch-provider-dispatch/<unique-id>/result.json` и journals.
Тест не назначает реальные bindings, не меняет пользовательскую БД/профили,
не устанавливает пакеты, не запускает ServiceManagement и не переключает runtime/UI.
Неопределённый callback не повторяется автоматически. Это доверенная in-process
модель, не sandbox для злонамеренного кода пакета.

## Installed read-only regression

`installed.mjs` вызывается через `scripts/invoke-update.ps1 -SessionId '<id>' -Command
'node tests/LaunchProviderDispatchSmoke/installed.mjs --capture <unique-evidence-dir>'`
перед штатным полным update, затем с `--check` и тем же каталогом после него. Wrapper
этой проверки сам ничего не публикует/перезапускает, только удерживает обе блокировки.
Script сравнивает profiles, presets/checks/panel, task statuses и plugin settings,
запрещает active managed applications перед рестартом, проверяет отсутствие обоих
launch-пакетов и identity Host/SDK. Подключён прежний сохраняемый visible/maximized
Google Chrome read-only сценарий ProjectPluginsSmoke; screenshots архивируются в
тот же unique evidence directory. UI/API writes запрещены. Это installed regression,
не доказательство переключения TaskApplicationRuntime или реального запуска SM.
