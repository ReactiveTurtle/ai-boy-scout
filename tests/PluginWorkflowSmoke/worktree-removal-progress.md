# Индикация upstream и удаления worktree

Скрипт: `D:\Projects\boy-scout\tests\PluginWorkflowSmoke\worktree-removal-progress.mjs`.

Повторный запуск из `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId worktree-status-check-c8f3a1 -Command 'node tests/PluginWorkflowSmoke/worktree-removal-progress.mjs'
```

Нужен работающий локальный TodoGraph с опубликованными UI/assets плагинов.
По умолчанию адрес `http://127.0.0.1:5207`; можно задать `TODOGRAPH_URL`.
Используется установленный Playwright из
`%LOCALAPPDATA%/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs`;
другой путь задаётся `PLAYWRIGHT_MODULE`.

Открывается видимый Chrome, сначала с максимизированным окном и `viewport: null`,
затем физическое окно сужается для проверки переноса. Скриншоты и результат:
`artifacts/worktree-status-progress/`.

Проверки: красный Missing upstream и неизменный нейтральный None; отмена без запроса;
искусственно задержанный ответ удаления, spinner/aria-busy и блокировка открытия;
видимость статуса при закрытом меню на широком/узком окне; reduced-motion;
ошибка без исчезновения строки; повтор исходного RequestId с новым ожиданием;
исчезновение строки только после квитанции Completed и обновления списка.

Данные проекта и ответы удаления подменяются в браузере. Реальные Git writes,
удаление файлов и backend-проверки безопасности удаления не выполняются.
Production API не менялся. Новых компонентов и зависимостей нет: локальный статус
использует существующие badge/icon и slot; контракт UI-события описан в
`docs/todograph-plugins.md`. Отдельное выделение компонента не требуется.
