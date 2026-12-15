# Проектные правила, закреплённые в запуске

Новый сохраняемый `ProcessRun` закрепляет текущую подтверждённую проектную версию для своего `(ProjectId, ProcessId)`. Последующие публикации не меняют этот выбор. Это **снимок требований**, а не доказательство их соблюдения: отдельные проверяющие и stage gate пока не подключены.

## Три разных состояния

В DTO чтения запуска поле `projectStageRules` отделено от `currentStageRules` (собственных правил текущего этапа):

| Значение | Смысл |
| --- | --- |
| `projectStageRules: null` | Исторический запуск без сведений о выборе проектной версии. Не считается пустым одобренным набором |
| Снимок с `version: null`, пустыми `rules`/`sources` | При создании нового запуска публикации для этой пары проекта/процесса не было. Отсутствие явно закреплено; поздняя публикация его не меняет |
| Снимок с `version` | Закреплена конкретная опубликованная версия, включая случай явно подтверждённого пустого `rules` |

Отсутствие публикации сохраняет прежнее поведение, но не означает, что выполнены все правила. Own stage rules остаются в stage snapshots и не смешиваются с проектными, даже при одинаковом строковом ID.

## Что сохраняется

Per-run snapshot содержит `runId`, `projectId`, `processId`, время capture, ссылку на публикацию (`id`, `number`, `collectionId/revision`, `processRevision`, `inputFingerprint`), редакции источников (путь/область/SHA-256/число UTF-16 символов) и полный принятый набор правил с цитатами и stage bindings.

Содержимое скопировано в immutable списки, включая вложенные цитаты/привязки. В `process_run_project_stage_rules` сохраняется JSON по RunId; его SHA-256 находится в `process_runs.ProjectStageRulesSha256`. Hash включает RunId и происхождение. Потерянная строка снимка при наличии hash — повреждение, а не повод объявить набор legacy/пустым. Новая миграция `20261117141836_PinRunProjectStageRules` не заполняет старые запуски сегодняшней версией; старый hash остаётся NULL.

Снимок самодостаточен для чтения требований: GET/дальнейшее сохранение не читает сегодняшние источники или current pointer и не заменяет набор. Цитируемые фрагменты, источники и identity версии сохраняются и после изменения live-данных. Полные исходные документы и human approval доступны через provenance публикации, пока соответствующая история существует.

## Создание и блокировка

Выбор и запись выполняются в общей SQLite-транзакции `EfProcessRunRepository.SaveCoreAsync` только при создании нового RunId. Этот путь общий для initial start, refresh/switch и replacement через definition recovery. Поэтому публикация не может заменить current между выбором и записью снимка.

Если публикация есть:

1. Проверяются ownership, current revision, immutable collection/input/approval и полнота решений.
2. Проверяется актуальность источников, определения/редакции процесса, каталога проекта и контракта. Снимок нового процесса должен совпадать с подтверждённой редакцией, а не только содержать похожие stage IDs.
3. Перед завершением repository save источники сверяются повторно. Неактуальность или недоступность **запрещает новый запуск** до нового сбора и подтверждения. Подтверждённый пустой набор подчиняется той же проверке.

Указатель, выбранный при capture, сериализован относительно других писателей SQLite; внешние файлы не входят в SQLite-транзакцию. Повторная сверка уменьшает окно гонки, но не обещает filesystem-lock после проверки. Более поздние изменения не переписывают уже созданный снимок; runtime-актуальность при будущих проверках — отдельная ответственность stage gate.

Сверяется закреплённый каталог проекта, из которого собраны требования. Это не автоматический импорт неизвестных инструкций выбранного позднее worktree.

Ошибка initial start не оставляет частичного run/history/snapshot. Ошибка replacement откатывает и перевод прежнего запуска в Superseded. В UI после неуспешной остановки/замены может потребоваться обновить состояние задачи; этот capture не продолжает и не запускает чужую работу.

## Повторное использование запуска

GET, retry этапа, изменение его модели и stop/resume сохраняют RunId и его набор. Они не перепроверяют свежесть новой публикации как условие capture и не подтягивают сегодняшнюю версию. Это не отменяет других действующих ограничений процесса и старого project-wide review.

Явный refresh/switch создаёт новый RunId и заново выбирает набор целевого процесса. Старый запуск остаётся историей со своим прежним снимком. Definition recovery также создаёт replacement и не получает отдельного обхода stale-policy. Нельзя заменить/снять закреплённый набор через обычный Save, передать готовый снимок в новый запуск или дописать его старому legacy RunId.

## Проверка и повторение

`tests/RunProjectStageRulesSmoke` использует настоящие ProcessRun/Process/approval HTTP endpoints, SQLite и repositories. Controlled collector draft и bounded stop transport не вызывают живую модель. Проверяются изоляция A/B, published/absent/empty/legacy, поздняя публикация, source/process/directory freshness, model/retry/stop-resume, refresh/switch/history/restart, SQL fault/rollback, изменение файла до commit, сериализация публикации со стартом и защита snapshot/hash/ownership/stage IDs.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId rule-review-design-7e81a4cf -Command '& ./.agent-work/tasks/rule-driven-review/verify-run-project-rules.ps1'
```

Общий runner также запускает существующие definition recovery, resume/ABA и collector/native/stage-storage/version/review регрессии. UI этого шага не меняется; прежние collector/review browser-сценарии выполняются в видимом Google Chrome через общий runner. Пользовательские данные и установленное приложение не обновляются.

Подтверждённый прогон 2026-11-17: `e577181c23f841fe990db50a95fc9c3a` — PASS всего выбранного runner. Capture evidence `artifacts/run-project-stage-rules/0a1fff2ea9534afebaa09f7d8fe2cf58`; актуализированный по BSR-000290 resume smoke проверил 12 вариантов готового JSON/prose+format с точными turn IDs. SQL error-log в negative fixtures recovery/approval является намеренной проверкой rollback/конкуренции, не отказом обычного capture.

Definition recovery регрессия здесь использует отсутствие публикации; полный recovery assessment с непустым Published набором отдельно не моделировался. Общий repository hook проверен этой регрессией, Published capture — отдельным HTTP/SQLite flow. Живые модели и stage-scoped execution/gate не входят в подтверждённый результат.

Следующий отдельный срез — [readonly план проверок execution](todograph-stage-rule-plan.md): код объединяет own/pinned project требования и проверяет точное назначение «один пункт — один CheckId». Это не запускает проверяющих и не открывает stage gate.
