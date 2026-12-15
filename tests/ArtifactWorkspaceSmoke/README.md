# Artifact workspace browser smoke

Из корня `C:\Users\denis.aktuganov\Desktop\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId "artifacts-recheck-$PID" -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/ArtifactWorkspaceSmoke/browser.mjs }'
```

Проверка установленного приложения без записи в задачи:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId "artifacts-live-recheck-$PID" -Command 'node tests/ArtifactWorkspaceSmoke/browser.mjs --live'
```

Chrome запускается видимым, максимизированным, с `viewport: null`; узкий сценарий меняет размер реального окна. Скрипт использует локальный Playwright по умолчанию; другой путь можно передать через `PLAYWRIGHT_MODULE`. `TODOGRAPH_URL` переопределяет `http://127.0.0.1:5207` для live-проверки.

Fixture обслуживает собранный UI и контролируемые HTTP-ответы. Она проверяет список/просмотр, копирование, галерею, точную редакцию/цитату/вложение черновика, запросы сохранения, типографику, фокус и пустые состояния. Это не проверка хранения backend. Его image/role регрессия остаётся в `tests/TaskImageArtifactsSmoke/browser.mjs` с настоящим API/SQLite.

`--live` выбирает реальную задачу с документами; проверяет чтение, переключения, локальный отменяемый черновик, картинку при наличии, широкий/узкий экран. Все изменяющие API-запросы блокируются. Комментарии агенту не отправляются.

Скриншоты: `artifacts/artifact-workspace/`.
