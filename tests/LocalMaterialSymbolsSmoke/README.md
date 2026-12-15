# Локальный Material Symbols

Проверяется официальный неизменённый WOFF2, его SHA-256/Git blob SHA-1/размер/сигнатура, лицензия, отсутствие внешних Google Fonts links в исходном и собранном entrypoint, совпадение production asset с исходником.

Команда из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/LocalMaterialSymbolsSmoke/check.mjs; if ($LASTEXITCODE -eq 0) { node tests/TaskGitBindingSmoke/browser.mjs } }'
```

`TaskGitBindingSmoke` импортирует browser assertion этого каталога и запускает реальный production UI в видимом Google Chrome с максимизированным окном, `viewport: null`. Внешние browser-запросы заблокированы и должны отсутствовать, локальный font/лицензия возвращают 200, font face загружен, CDP подтверждает custom font Material Symbols Rounded и одну иконку-глиф на реальном `app-icon` (не просто строку ligature в fallback-шрифте).

После штатной static UI публикации:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'node tests/TaskGitBindingSmoke/browser.mjs --live'
```

Evidence: `artifacts/task-git-binding/{fixture,live}/result.json` и screenshots. Никаких изменений настоящих задач; внешние browser API и mutating API calls запрещены. Проверка не утверждает, что все остальные зависимости всего приложения доступны без сети: подтверждается локальная поставка/рендеринг шрифта и отсутствие внешних запросов на проверенной странице.
