# Сохранение места в разделе проектов

Видимый Google Chrome, развёрнутое окно, `viewport: null`. Fixture использует собранный UI и не изменяет БД. Проверяет маршрут и вкладку, клик в корень, хлебные крошки, reload/history, прямые ссылки, изоляцию задач, архив/настройки/правила, узкое окно с длинными русскими названиями, удалённые объекты, отказ API и storage.

Из корня репозитория:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId project-navigation-state-6a4f2c -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/ProjectNavigationStateSmoke/browser.mjs }'
```

Проверка опубликованного приложения (`http://127.0.0.1:5207`):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId project-navigation-state-6a4f2c -Command 'node tests/ProjectNavigationStateSmoke/browser.mjs --live'
```

Другие сессии должны использовать собственный уникальный `SessionId`. Путь к модулю Playwright можно задать через `PLAYWRIGHT_MODULE`, адрес приложения — через `TODOGRAPH_URL`. Live-проверка выбирает существующую задачу и запрещает изменяющие API-запросы. Снимки сохраняются в `artifacts/project-navigation-state/`.

Вкладка задачи отражается в query-параметре `panel`: `progress`, `task`, `artifacts`, `timeline`, `analysis`, `application`. Явное значение имеет приоритет над сохранённой вкладкой этой задачи; недопустимое значение открывает «Сейчас». Смена вкладки заменяет текущую запись истории, не создавая по записи на каждую вкладку. Корень `/` всегда остаётся прямым переходом к списку проектов.
