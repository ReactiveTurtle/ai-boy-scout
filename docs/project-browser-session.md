# `_TLTICKET` для браузерных проверок Service Management

Отдельного раздела в TodoGraph **нет**. Для локального Service Management на компьютере denis.aktuganov cookie хранится в одном файле, доступном агентам и общем для всех worktree:

`%LOCALAPPDATA%\opencode\service-management\tlticket.json`

Точный путь: `C:\Users\denis.aktuganov\AppData\Local\opencode\service-management\tlticket.json`. JSON содержит `cookieName: "_TLTICKET"`, `host: "travelline"`, `value`, `updatedAt`. Пока пользователь не предоставил cookie, `value` пустое. Файл находится вне Git и TodoGraph; он не входит в резервную копию SQLite и не удаляется при cleanup стенда.

Правило записано в личных инструкциях OpenCode для service-management, skills `service-management-ui`/`service-management-worktree-stand`, а также в первоначальном и post-review Playwright-этапах процесса. Агент читает файл внутри исполняемого сценария перед входом. Если cookie отсутствует/нерабочая, запрашивает новую. **Когда пользователь прислал значение, агент сам атомарно заменяет файл**, перечитывает его и один раз повторяет вход, не ограничиваясь текущим браузером и не отправляя пользователя в настройки TodoGraph.

Модуль локального workflow: `%USERPROFILE%\.config\opencode\skills\service-management-ui\scripts\local-tlticket.mjs`. `applyTicket(context, manifest.appUrl)` заново читает файл, проверяет доверенный host `travelline` и устанавливает cookie. URL/порт всегда берётся из manifest. `saveTicket(value)` или CLI `save` со значением через stdin (не argv) атомарно заменяет файл; CLI `status` не печатает значение. Подробности: `service-management-ui/references/local-tlticket.md` в личном каталоге skills.

Это открытый секрет, доступный агентам, не изолированный vault. Не коммитить его и не повторять в ответах, отчётах, исходниках, логах, trace, HAR, screenshot или storageState. Не записывать auth traffic. Секрет, присланный в чат, остаётся в его истории и может попасть в запись инструментального ввода: сокрытие/очистка истории не обещается. Cookies привязаны к хосту/пути, **не порту**; необходим отдельный Chrome profile/context стенда. HTTP не шифрует cookie. Нельзя переносить её на чужой хост, обходить MFA/CAPTCHA или считать наличие файла доказательством успешной авторизации. Автоматического извлечения cookie из чужого Chrome и переноса server Set-Cookie в файл нет; срок действия контролирует Service Management.

## Проверка с синтетическими cookies

Из корня boy-scout (Chrome видимый, развёрнутый, viewport:null, без resize):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId project-cookie-a71e9c -Command 'node tests/LocalTlticketPolicySmoke/file-browser.mjs C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\node_modules\playwright; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LocalTlticketPolicySmoke }'
```

Скрипт `tests/LocalTlticketPolicySmoke/file-browser.mjs` проверяет чтение/сохранение через stdin, замену, отказ старого значения и повторный вход в Chrome на синтетический endpoint. Файл пользователя не читает/не изменяет: используется временный LOCALAPPDATA только дочернего тестового процесса. .NET smoke проверяет текст двух этапов и HTTP/SQLite/revision/idempotence/preservation. Настоящий вход в Service Management проверяется отдельно, после получения cookie пользователя.

Проверка отсутствия отдельного раздела в установленном TodoGraph, без чтения/записи cookie:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId project-cookie-a71e9c -Command 'node tests/LocalTlticketPolicySmoke/installed.mjs C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\node_modules\playwright'
```
