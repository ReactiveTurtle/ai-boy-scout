# Development environment boundary spike (ITR-044)

Из корня `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/WorkshopDevelopmentEnvironmentSpike/run.ps1'
```

Используется только уже установленный официальный Node24.18.0 mirror image, его
точный локальный image ID закрепляется до запуска. Ничего не скачивается, чужие
custom images не исполняются. Исходники/SDK — собственные fixture files в новом
`artifacts/plugin-workshop/dev-environment-<id>`, не плагины пользователя.

Настоящий shell запускает source-owned script и обычный `npm test` с built-in
Node test runner. Генерируемый исходник и proof пишутся в writable workspace.
Read-only SDK canary доступен для чтения, но overwrite/create дают EROFS; его
host SHA-256 не меняется. Фактический Docker inspect проверяет два bind mounts
(workspace RW, SDK RO), user1000, readonly root, cap-drop ALL, no privileged,
network none. Docker socket и host root не монтируются. Родитель контролирует
deadline и удаляет только собственный container ID/name. `result.json` и
`container.log` сохраняют evidence и ограничения.

Это **не** готовая команда мастерской и не sandbox-аудит: нет интеграции с
SessionManagement, host receipts/Stop/recovery, публикации или синхронизации
исходников. Windows/.NET SDK/native/rebase/browser сценарии не проверены,
NuGet/npm downloads/restore не разрешены и не проверены. Перед рабочим writable
mount нужны отдельные защиты reparse/hardlinks и сохранения чужих правок;
копия workspace с host-mediated apply требует отдельного решения. Нельзя на
основании этого PASS включать native shell с правами TodoGraph или объявлять
полный цикл разработки реализованным.

## Windows: только после готовности компонента и согласованной перезагрузки

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/WorkshopDevelopmentEnvironmentSpike/windows.ps1'
```

Не устанавливает features/SDK и не перезапускает хост. Отказывается от запуска,
если Sandbox ещё не готов или уже есть другой Sandbox client. Создаёт собственный
`.wsb` с двумя mapped folders (input RO, workspace RW), без network/clipboard/
audio/video/printer/vGPU и с ProtectedClient. Guest-only скрипт перед любыми
действиями проверяет WDAGUtilityAccount/свой canary; запускает обычный generated
PowerShell script и native cmd command, проверяет отказ записи в RO mapping,
пишет результат и вызывает shutdown **только внутри guest**. Host canary SHA-256
проверяется повторно. Другие VM/процессы не останавливаются; неполученный результат
оставляет точный адрес исходного probe, не вызывает автоматический повтор.

До фактического PASS это только сохраняемый сценарий, не доказательство запуска.
Подготовка .NET10/Node/Git, lifecycle/cleanup всей VM, plugin source sync,
SessionManagement и tool integration остаются отдельными проверяемыми шагами.

До готовности Windows можно проверить только синтаксис, без запуска guest:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/WorkshopDevelopmentEnvironmentSpike/syntax.ps1'
```
