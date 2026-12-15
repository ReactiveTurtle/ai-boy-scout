# Изолированный manifest I/O реального launcher

Из корня boy-scout:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId launcher-manifest-manual-7e41 -Command '& ./tests/LauncherManifestSmoke/Verify-LauncherManifest.ps1'
```

По умолчанию читается `C:\projects\service-management\.todograph\launch\local-stand`. `-LauncherDirectory` позволяет указать каталог с **теми же уже проверенными байтами**, но не отменяет SHA allowlist.

Проверка привязана к трём явно просмотренным версиям `Run-Stand.ps1`, `Read-Stand.ps1`, `Write-StandJsonAtomically.ps1`. Неизвестный SHA — отказ с запросом нового review, а не автоматическое доверие изменённому коду. SHA проверяются до/после сценариев. Исходники не меняются. Приватные byte-identical копии и `result.json` остаются в `artifacts/launcher-manifest/<id>/`.

## Что действительно исполняется

- Из PowerShell AST актуального Run-Stand импортируется **только** просмотренная функция `Save-State`, с fixture state/manifest paths. Top-level Run-Stand, git, build, Windows Job, HTTP и запуск приложений **не выполняются**.
- Актуальный helper вызывается на временных JSON: создание/замена двух manifests, UTF-8/Unicode, старый и новый snapshots при совместимом читателе, временный и постоянный sharing conflict, сохранение target/кода/пути и уборка собственного `.tmp`.
- Byte-identical **копия** Read-Stand выполняется в отдельном fake project tree. `LOCALAPPDATA` указывает на fixture root только на время проверки и восстанавливается в finally. Docker и CIM заменены строгими функциями, проверяющими точный запрос и возвращающими synthetic metadata. Реальные Docker/CIM/native команды из этого пути не вызываются.
- Проверяются read-only inspection, отказ task/path identity, занятая owner lease, live owned process/container, неизвестный Docker status, foreign private-directory, PID reuse, Finalize только fixture private appsettings и обе cleanup-записи.

Это проверка **текущих reviewed snapshots**, не sandbox для будущего произвольного agent patch и не готовый универсальный repair-profile checker. После изменения исходников нужен review прежде, чем разрешать их исполнение. Полный launcher здесь принципиально не запускается.

## Границы

Нынешний shared helper использует до 40 попыток по 50 ms для Win32 32/1175; тест фиксирует его фактическую политику, не меняет её и не приравнивает к 500-ms политике TodoGraph `RepairFileTools`. Постоянный sharing conflict проверяет целостность и диагностику, а не наличие именно такого holder во время старого сбоя.

Успешный результат не доказывает исторический target/HResult/holder, доступность ServiceManagement/ready manifest, Docker routing, native UI, безопасный nested build или готовность пользовательской задачи. Не изменяются реальные manifest, installed DB, launch profile, source scripts и ответы/согласования. Исключение внешнего FIFO coordinator ITR-034 здесь **не используется**: весь тест под original invoke-verify.

## Диагностика отказов (ITR-036)

Проверка актуального patch Run/Read на искусственных сбоях, затем manifest-регрессия в одной блокировке:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId launcher-diagnostics-manual-7e41 -Command '& ./tests/LauncherManifestSmoke/Verify-LauncherDiagnostics.ps1; if ($?) { & ./tests/LauncherManifestSmoke/Verify-LauncherManifest.ps1 }'
```

`Verify-LauncherDiagnostics.ps1` исполняет из AST только source functions и настоящие catch/finally, подставляя fault body вместо Run top-level. Byte-identical Read copy работает на synthetic task/manifests с fake Docker/CIM. Проверяет сохранение **того же** primary exception при cleanup failure, отдельный cleanup-only отказ, два фактических manifest sharing failures (оба target), повторные failed/stopped save failures, освобождение leases, недоступный/занятый/полный logger и отсутствие synthetic secret из message/TargetObject/state в JSONL. Read-Stand проверяет недоверенную identity/директорию и ошибки записи первого/второго Finalize manifest. Никакой настоящий owner/manifest не используется.

До исправления primary masking воспроизводится по сохранённому исходному snapshot `artifacts/launcher-diagnostics/baseline-itr036-d71c9a/Run-Stand.ps1` (SHA pinned в тесте). Это локальная machine-specific проверка, как и source path; baseline сохранён перед patch и необходим для повторения before/after сценария. Тест не создаёт/не подменяет отсутствующий baseline. Evidence текущего прогона — `artifacts/launcher-diagnostics/<id>/result.json`, generated harness scripts и private JSONL. Они содержат только synthetic данные; настоящие private logs приложения не копируются.

### Контракт новых private журналов

- Run: `<runDirectory>/launcher-errors.jsonl`; события `manifest-write`, `primary`, `failed-state-write`, `stopped-state-write`, `cleanup`, `lease-release`.
- Read/Finalize: `<project>/.todograph/runtime/stands/<TaskId N>/read-stand-errors.jsonl`; `read-primary` и `lease-release`. Путь вычисляется из TaskId, не берётся из ещё не проверенного `state.runDirectory`.
- Только task identity, время/фаза/kind, точный host-derived manifest/lease target, source line и до восьми безопасных кадров известных PS1, до восьми exception types/HResult/Win32. **Нет** Message, raw ErrorRecord/ScriptStackTrace/command line, InvocationInfo.Line, TargetObject, state JSON, конфигурации/cookie/секретов.
- Лимит **256 KiB** на файл; после достижения новые записи не добавляются. Недоступность/переполнение/занятость журнала не изменяют исходное исключение: выводится только фиксированный `SM_STAND_DIAGNOSTIC_UNAVAILABLE`, без текста отказа/секретов. Это best-effort diagnostics, не обещание durability при аварии/ошибке диска и не ротация логов.
- Отказы до создания private run directory/инициализации диагностики в Run по-прежнему возвращаются вызывающему коду без такого журнала. Исторические отказы задним числом не восстанавливаются. На успешном обычном пути журнал не создаётся.

Два logger-body намеренно одинаковы в двух разрешённых writable scripts: общий helper остаётся read-only, новая зависимость/файл в local-stand не добавляется. Cleanup operations/ownership guards и retry policy не расширены; изменено только сохранение ошибки, не позволяющее вторичной cleanup failure заменить primary.
