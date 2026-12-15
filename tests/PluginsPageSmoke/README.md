# Проверка менеджера плагинов

Из корня `D:\Projects\boy-scout`:

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId plugins-page-manual-4ed321 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node tests/PluginsPageSmoke/view-model.cjs; if ($LASTEXITCODE -eq 0) { node tests/PluginsPageSmoke/browser.mjs }'
```

`browser.mjs` запускает видимый Google Chrome (`start-maximized`, `viewport: null`), отдаёт настоящий production UI через временный localhost static server и перехватывает API изолированными fixtures. Не обращается к реальному API и не меняет установленные плагины. Проверяет выбор/поиск/фильтр, Disabled/Failed, корректное состояние до перезапуска и квитанции, ошибку сохранения, пустой и недоступный каталог. Размеры шрифтов, переносы, отсутствие горизонтального обрезания проверяются в развёрнутом окне и после физического resize окна до 520 px; дополнительно проверяется 125% root text size. Screenshots/result: `artifacts/plugins-page/fixture/`.

После штатного `npm.cmd run deploy:todo-graph-ui -- -SessionId <session>`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId plugins-page-manual-4ed321 -Command 'node tests/PluginsPageSmoke/browser.mjs --installed'
```

Installed mode проверяет `http://127.0.0.1:5207/plugins`, реальные каталог/выбор/поиск/фильтр и wide/narrow typography. Все API writes блокируются и считаются ошибкой. Включение/отключение реальных пакетов и перезапуск API намеренно не выполняются. Screenshots/result: `artifacts/plugins-page/installed/`.

Проверка представления метаданных: область действия отделена от мест интерфейса;
технические UI slots не выдаются за описание или возможности плагина. Известные
точки имеют понятные названия, повторные contributions одного slot показываются
одним пунктом, места не дублируются в карточке списка или абзаце описания. Поиск
учитывает область и места. Fixture включает проект ServiceManagement, backend-only
пакет без UI и неизвестную точку интерфейса. Installed mode требует установленный
проектный пакет с repository.row-actions/worktree.toolbar/worktree.tab.
Снимки `project-locations-wide.png` и `project-locations-narrow-detail.png`
показывают изменённый сценарий; `geometry.json` содержит размеры и переносы.

Проверено 08.12.2026: ViewModel, production fixture и установленный UI прошли;
installed-проверка не выполнила ни одной API-записи. Область/список UI-точек,
поиск, размеры 1920/504 px и масштаб текста 125% проверены в видимом Chrome.
Реальное включение/отключение пакетов не проверялось и не менялось.
Новые общие компоненты/зависимости не нужны: это локальное представление каталога,
переиспользующее существующие иконки и токены типографики.

При необходимости задайте `TODOGRAPH_URL` и `PLAYWRIGHT_MODULE` (путь к `playwright/index.mjs`). По умолчанию используется уже имеющийся Playwright в `%LOCALAPPDATA%\Temp\opencode\repair-chain-browser-a91d\node_modules`.
