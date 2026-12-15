# Полное удаление прежнего «Самоулучшения»

Раздел удалён из навигации и маршрутов host UI, включая условные ссылки из
входящих, процесса, настроек проекта и анализа задачи. Старый `/feedback`
обрабатывает общий fallback на главную. Удалены также исходники UI, серверный
координатор, API, workers, repair/continuation, AI-author и связанная история.
Архив не создаётся. Граница: `docs/self-improvement-removal.md`.

Проверка установленного приложения в видимом Google Chrome: главное меню,
переход в процессы, старая закладка с query, перезагрузка, широкий и узкий экран;
отсутствие JS-ошибок, горизонтального overflow и запросов API feedback.
Условные точки входа дополнительно проверяются по исходникам. Браузерный тест
не отправляет сообщения, не запускает процессы и не меняет данные пользователя.

Изолированный `Program.cs` создаёт старую БД со всеми 11 удаляемыми таблицами,
проверяет remote deletion failure/retry через SessionManagement adapter,
ownership и active-profile guards, удаление repair/launch candidate файлов,
сохранность опубликованных scripts/profile, задач/процесса и source native-сессии;
затем применяет миграцию и проверяет отсутствие схемы/handoff-полей и безопасный
Blocked старого ожидания. Повторный запуск cleanup не вызывает провайдер.
`AppHostSmoke` проверяет 404 прежних API на настоящем HTTP host и свежую БД.

Изолированная цепочка (не меняет установленную БД):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '& ./tests/RemoveSelfImprovementSmoke/verify.ps1'
```

После штатного обновления проверка установленной БД/файлов/API:
`installed.mjs --before` перед обновлением, `installed.mjs` после него (оба через
invoke-verify). Baseline содержит только hashes независимых данных/опубликованных
файлов, не БД или историю самоулучшения. Он позволяет проверить их сохранность.
Если другое штатное обновление уже применило миграцию до baseline, installed check
не изобретает прежний hash: проверяет удаление/читаемость опубликованных файлов и
явно пишет preservationBaselineAvailable=false. Полное сравнение before/after
для этой установки тогда не подтверждено; isolated preservation check остаётся
отдельным доказательством, а не утверждением о прежних байтах рабочей БД.

Повторный запуск из корня репозитория (нужен работающий TodoGraph на порту 5207):

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\npm-cache\_npx\31e32ef8478fbf80\node_modules\playwright\index.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/RemoveSelfImprovementSmoke/browser.mjs'
```

`PLAYWRIGHT_MODULE` указывает на существующую установку Playwright, тест ничего
не устанавливает. `TODOGRAPH_URL` позволяет явно выбрать другой экземпляр.
Скриншоты: `artifacts/remove-self-improvement/after-wide.png` и
`artifacts/remove-self-improvement/after-narrow.png`.
`REMOVAL_SCREENSHOTS` задаёт отдельный evidence-каталог без перезаписи ранее
выбранного/прикреплённого PNG; финальная публикация — `final-published` и
`final-published-r2` под тем же корневым каталогом.

Статус проверки и штатной локальной публикации —
`.agent-work/tasks/remove-self-improvement/index.md`. Сборка не доказывает
очистку установленного приложения: после обновления требуется отдельная проверка.

03.12.2026 финальное штатное обновление и последующие installed DB/files/API и
wide/narrow Chrome проверки прошли. Очередь анализа и отдельный destructive
retirement/deep-down-up fixture прошли;24consumer projects собираются. Общая
`verify.ps1` остаётся не полностью проходящей из-за отдельно зафиксированных
legacy-fixture проблем BSR-000499/386/504/506; не считать частные PASS её полным PASS.
