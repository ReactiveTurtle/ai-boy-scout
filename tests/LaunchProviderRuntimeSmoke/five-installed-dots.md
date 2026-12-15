# Пять индикаторов установленного Service Management

Поставка1.0.7.2 — metadata-only из clean original1.0.7.1, без изменения backend,
скриптов, exports/dependencies/API и без рестарта host. nginx — пятый компонент
launchPresentation, не infrastructure. Это не установка standalone2.0.0.

Сохраняемый повтор на установленной1.0.7.2 + application-launch1.3.2:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/LaunchProviderRuntimeSmoke/dots-installed.mjs artifacts/five-installed-dots-repeat-<unique> --five'
```

Visible Google Chrome/maximized/viewport:null, --disable-gpu как ранее разрешено.
Сетевые writes блокируются до отправки. Проверка: настоящие5точек в row-tags и
worktree.toolbar, fixedorder/nativetitles, тонкийконтур/28px, Space/Escape/focus,
popover в границах окна/без сдвига соседних карточек, one-popover/unmountcleanup.
В конце — настоящие installed screenshots. Реальные SM команды не выполняются.

`--fixtures` дополнительно включает маркированные клиентские состояния/last-good/
ошибку/повтор и build transport, перехваченный до сети (не настоящая сборка SM).
В пяти-точечном состоянии nginx намеренно Unknown — не stopped. UI model tests
не заменяют actual visual check. PNG открывать штатным image read OpenCode.
