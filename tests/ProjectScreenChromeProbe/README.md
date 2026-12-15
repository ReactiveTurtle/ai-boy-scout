# Минимальная диагностика Chrome (ITR-099)

## Node/ASP.NET control (ITR-101)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/ProjectScreenChromeProbe/compare-servers.ps1'
```

Собирается только standalone `AspNet/AspNetProbe.csproj` (.NET10 Web SDK,
без package/project references). TodoGraph/плагины/host UI не собираются и не
устанавливаются. Тот же runner сравнивает Node → ASP.NET в одном Chrome,
в обоих контекстах одинаковый read-only route guard. Node записывает HTML-файл,
ASP.NET отдаёт те же байты; preflight проверяет SHA256 до старта браузера.
Cache-Control/Connection/Content-Length заданы одинаково; остальные реальные
headers и оба server request traces сохраняются. Нет авто-повтора/GPU flags.

Артефакты — `artifacts/project-screen-chrome/servers-<UUID>/`: comparison.json,
document.html, aspnet-server.json с собственным PID/URL/hash, node.png/aspnet.png,
stdout/stderr/invocation. Закрываются только свои Chrome и spawned ASP.NET process.
Это диагностическое сравнение серверов, не full UI proof и не доказательство
общей причинности по единственному последовательному измерению.

## Request interception control (ITR-100)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/ProjectScreenChromeProbe/compare-interception.ps1'
```

Один свежий обычный visible Chrome, отдельный известный profile, два контекста
последовательно с одинаковой собственной HTML-страницей/сервером. Первый без route,
второй с read-only context.route/continue. Нет TodoGraph/API/builds/GPU flags,
смены браузера, автоматического retry или запуска внешнего JS. Полный текст HTML
константный, без внешних ссылок. Сохраняются server requests, route entry/completion,
response/failure events, timings/версия, DOM click и два PNG. Readiness60s,
functional/capture15s, context/drain10s, managed browser close15s, parent5min.

Evidence — `artifacts/project-screen-chrome/interception-<UUID>/comparison.json`,
`without-route.png`, `with-route.png`, invocation/stdout/stderr. Неполный bootstrap
или cleanup не считается PASS. Один сравнительный запуск не доказывает общую
причинность: время/прогрев/контексты различаются, intermittent сбой может не повториться.
Product guard при этом не снимается: без interception открыт только константный HTML.

## Исходный navigation/readiness probe

Из `D:/Projects/boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/ProjectScreenChromeProbe/run.ps1'
```

Wrapper сохраняет read-only Windows input-desktop/session snapshot, затем один раз
исполняет существующий `tests/DevelopmentDialogueSmoke/chrome-navigation-probe.mjs
--fresh --slow-startup` без изменения его исходников. Нет dotnet/npm builds,
TodoGraph API, установки, GPU flags, headless/другого браузера или правок настроек.

Собственные invocation/логи/desktop — `artifacts/project-screen-chrome/<UUID>/`.
Probe сохраняет CDP/HTTP result и PNG в напечатанный им
`artifacts/coordinator-navigation-probe-<timestamp>/`. Используется существующая
локальная Playwright installation, автоматического restore/install нет.

Parent deadline5min завершает только собственный Node child. После отказа не
перезапускать автоматически; до любого Chrome cleanup подтвердить exact dedicated
profile/PID. Процессы пользователя/других сессий не затрагиваются. Это исследование
стенда, не UI proof/refined package acceptance и не исправление Chrome.

Для отдельной проверки process wrapper (без браузера):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/ProjectScreenChromeProbe/verify-process.ps1'
```

Проверяет сохранение exit0/exit7/stdout/stderr retained System.Diagnostics.Process.
Пустой/неизвестный exitcode никогда не трактуется как успех.
