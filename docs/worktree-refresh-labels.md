# Подписи обновления worktree — wish12 / ITR-001

Владелец: `git-worktrees`, UI-only версия 2.3.16. Тема: компактная строка
обновления списка без пояснений о закреплении и размерах.

## Границы

- Удалены абзац «Закреплённые worktree…» и строка «Следующее обновление…».
- «Обновить» использует UI-003 outlined/gray, inline busy только при ручном запросе.
- Рядом остаётся серверное время последнего успешного снимка и интервал из
  `catalog.intervalSeconds`: секунды, целые минуты или целые часы без округления.
  При отсутствии подтверждённого интервала он явно неизвестен.
- Не меняются polling 2500 ms, backend, scheduler, pinned/browser storage,
  отдельный расчёт размеров (1800 s), фильтры, last-good, поведение refresh/retry.
- Нет новых зависимостей, host/API-контрактов или агентских операций.
  Специальные инструкции агентам для изменения подписей не нужны.
- Wish9 (удаление), wish10 (ошибки contributions), wish11 (очередь OpenCode)
  не входят в этот patch. Их worktree не изменяются.

## Подготовка и повторение

`tests/WorktreeCatalogSmoke/prepare-refresh-release.ps1` под verify lock собирает
только UI, копирует проверенный original 2.3.15 и сверяет побайтовую неизменность
backend/остальных файлов. Полный manifest сравнивается за исключением версии и
даты выпуска. Пакет не устанавливается этим скриптом.

В выделенном worktree используется существующий набор npm-зависимостей основной
копии через локальную junction `src/TodoGraph.WebApp/node_modules`; установки и
изменения зависимостей нет. Общая build/test блокировка берётся wrapper-ом основной
копии, сама команда выполняется в worktree12.

Сохраняемый браузерный runner:
`tests/WorktreeCatalogSmoke/refresh-labels-installed.mjs <новый-output> <пакет>`.
Требует `BOY_SCOUT_VERIFY_SESSION` через штатный `invoke-verify.ps1`.
Google Chrome видимый, `--start-maximized`, `viewport:null`.
`--live-only` сохраняет первый реальный экран до controlled проверок.

Runner сверяет SHA256 установленного JS с пакетом, показывает настоящий экран,
затем подменяет **только в своём браузере** ответы catalog/sizes: задержанный
фоновый poll, ошибка, ручной Enter/Space, busy/duplicate guard, last-good/time,
сохранение ввода/строк/scroll, подтверждённое новое время, единицы интервала,
reduced-motion и focus. POST catalog/sizes перехватываются, остальные записи
блокируются. Реальные удаления, SM-команды и AInbox decisions не выполняются.

## Статус

Установлено штатным scoped updater: операция
`6df07631-4ad0-46c1-90c9-59685ca9698b`, Completed / Running / 2.3.16.
Host и соседние пакеты не перезапускались. Все 20 неизменяемых файлов backend/пакета
побайтно совпали с original2.3.15; установленный JS совпал с подготовленным SHA256.

Первый просмотр установленного UI: `artifacts/wish12-live-r1/installed-live.png`.
Основная браузерная проверка `wish12-checks-r1`:12checks PASS,0pageerrors,
0production writes. Время снимка не менялось на старте/ошибке/ACK ручного запроса,
менялось только на подтверждённом новом observedAt. Последние данные и ввод
сохранялись. Проверены Enter/Space, UI-003 busy/duplicate guard, focus, reduced-motion,
14px кнопка, секунды/минуты/часы и дробный интервал.

Расширенный r2 выявил ошибку теста: прокручивается host `.page-host`, а не window.
Runner исправлен для проверки **ненулевого scrollTop реального контейнера**;
код установленного плагина от этого не менялся.
Финальный `wish12-checks-r3`:13checks PASS,0pageerrors,0production writes;
ненулевой scrollTop сохранился после фонового обновления.
После интеграции main6505901 (merge221d2d7) повторены все13checks:
`wish12-post-main-r1` PASS,0pageerrors,0production writes. Исходники пакета,
общего UI SDK, lockfile и UI builder после merge совпали с103f9fc, поэтому
установленный проверенный пакет не пересобирался и повторно не публиковался.

PNG ключевых состояний просмотрены; строка обновления не обрезается, сохранённый
список остаётся видимым при ошибке, busy локален кнопке. Ошибки/новое время в
fixture-файлах — browser-only controlled ответы, не реальные отказы backend.
Реальные сбои storage/сети backend и screen reader не проверялись; узкие viewport
не запускались. Не выполнялись удаления пользовательских worktree, SM Start/Stop/build
или AInbox decisions.

Концепт `wish12-ui-concept.png` получен через ChatGPT Images runtime,
`openai/gpt-image-2`, prompt строго «Улучши UI». Live provider/config/editing support
проверены штатным скриптом; fallback запрещён. Концепт показан и критически оценён:
предложено отдельно сократить подпись до «Автообновление» с полным доступным именем;
декор, новые dropdown/checkbox и вымышленные MR-статусы не переносятся.
Из концепта ничего автоматически не реализовано.

Артефакты и чистый пакет перед удалением worktree через `wishes finish` сохраняются
в `%LOCALAPPDATA%/Temp/opencode/wish12-verified-ses_d7ce74bc5ffeDsLKSiZc2cHT7k`.
Там `git-worktrees/` — проверенный original2.3.16 для следующего обновления,
`live/` и `checks/` — PNG/result.json без профилей Chrome.
`post-main/` — финальный повтор; актуальный реальный экран —
`post-main/installed-live.png`, controlled состояния помечены `fixture-`.

Повторная проверка из основной копии после интеграции (выбрать новый output):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/WorktreeCatalogSmoke/refresh-labels-installed.mjs artifacts/wish12-repeat-new "$env:LOCALAPPDATA/Temp/opencode/wish12-verified-ses_d7ce74bc5ffeDsLKSiZc2cHT7k/git-worktrees"'
```
