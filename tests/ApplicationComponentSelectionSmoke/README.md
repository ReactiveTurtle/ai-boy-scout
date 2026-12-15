# Выбор компонентов запуска в UI

Видимый Google Chrome, настоящее maximized-окно, viewport:null; узкая проверка меняет размер окна и затем возвращает maximized. Читает существующую задачу с profile.startComponents. Все записи перехватываются браузером: приложения и проектные скрипты не запускаются и не меняются.

Из корня репозитория (замените SessionId при ручном повторе):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId application-selection-manual-a18c -Command 'node tests/ApplicationComponentSelectionSmoke/browser.cjs C:\Users\denis.aktuganov\.config\opencode\node_modules\playwright http://127.0.0.1:5207 37db93da-0111-4b8f-ba22-db7b003d91bb d32863e9-6c0b-4d0e-a73d-8240569cfdaf artifacts/application-component-selection/manual'
```

Добавление `--built` последним аргументом проверяет предварительно собранные файлы из src/TodoGraph.Api/wwwroot вместо опубликованных assets. Для цепочки build → smoke используйте один invoke-verify с условием успеха build.

Проверки: нет default selection, зависимости выбираются явно, точный набор в POST, одиночный/полный состав, блокировка повторов во время запроса, сохранение выбора после ошибки и status refresh, сброс при новой версии/reload, legacy {}, wide/narrow с длинной русской подписью и вычисленными размерами. Backend запуск настоящего Service Management не проверяется.
