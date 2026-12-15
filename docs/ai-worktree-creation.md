# Создание worktree с ИИ

В каталоге репозитория **«Создать worktree» → описание задачи → модель/режим →
«Создать с ИИ»**. ИИ подбирает непосредственную базу, новое имя ветки и папки по
описанию, локальным refs и правилам проекта. При неопределённости задаёт конкретный
вопрос прямо в диалоге; ответ продолжает исходное уточнение. При достаточных данных
приложение создаёт worktree без второго подтверждения ручных полей.

Раздел **«Вручную»** сохраняет выбор базы/имён и подключение свободной существующей
локальной ветки. ИИ-сценарий создаёт только **новую** ветку. Новая пара — без upstream,
fetch, push и изменения текущей рабочей копии. Existing-режим сохраняет прежний tracking.
Создание не означает разрешения на разработку, запуск приложения, commit или публикацию.

## Данные и ограничения

Host собирает из canonical checkout проекта:
- полные `refs/heads/*`, `refs/remotes/*` с SHA (без symbolic remote HEAD);
- `git worktree list --porcelain -z`;
- `AGENTS.md` и проектные `create-branch`/`create-task-worktree` `SKILL.md`
  из `.opencode/skills` и `.agents/skills`, включая явное отсутствие каждого файла;
- подтверждённую историю описания/уточнений именно этого запроса.

Снимок refs — **локальное наблюдение**, не свежий fetch. GitLab/MR, внешние/ссылочные
руководства и другие не переданные сведения ИИ не выдумывает: если они необходимы,
он задаёт вопрос. Это не универсальный агент с shell/MCP/доступом к произвольным файлам.
Правила читаются как данные для выбора базы/имён; инструкции выполнить код/изменить
permissions из этих текстов не исполняются. Symlink/junction запрещены.

Файл правил ограничен 64 КиБ, полный контекст — 128 КиБ UTF-8, без усечения; описание
или ответ — до 8000 символов, до восьми уточнений. Превышение блокирует ИИ-сценарий,
ручная форма остаётся доступна. Модель/режим выбираются явно и запоминаются для проекта
с отдельным purpose `plugin:worktree-create`; ошибка не подставляет другую модель.

## API плагина

`POST /api/plugins/git-worktrees/projects/<projectId>/create-ai`:

```json
{
  "requestId": "<новый GUID>",
  "description": "описание задачи или ответ на уточнение",
  "model": "provider/model",
  "variant": null,
  "previousRequestId": null
}
```

Для ответа `previousRequestId` — точный ID завершённого `Question` того же проекта,
с исходными моделью/режимом. Историю восстанавливает сервер, не клиентский пересказ.
Одно уточнение принимает только один новый ответ; тот же RequestId с теми же аргументами
возвращает исходную квитанцию. Дополнительный POST не нужен при обычном ожидании ответа.

Квитанция `Completed.result` имеет:
- `kind: Question`, `question`, `history`, `model`, `variant` — Git не запускался;
- `kind: Created`, `directory`, `branch`, `baseRef`, `startCommit`, `reason`,
  `upstream: null`, `localOnly: true`, `pushed: false` — проверенное создание;
- `kind: Failed`, `error`, `gitStarted: false` — подтверждённая ошибка модели/формата
  либо устаревший снимок до Git-создания; новое действие допускается отдельным нажатием.

Неопределённый исход — HTTP409 `state: Unknown`, исходный RequestId сохраняется.
Проверка — exact replay или прежний
`GET /api/plugins/git-worktrees/projects/<projectId>/receipts/<requestId>`.
Это историческая квитанция, не право заново создать удалённый worktree.
При разрыве/Unknown не отправлять input и не создавать пару под новым ID автоматически.
Не обходить отказ через shell, прямую БД или другой endpoint. Выключенный плагин даёт403;
отключение проекта повторно проверяется после ответа модели перед созданием.

До отправки UI сохраняет pending intent, подтверждённый вопрос — до удаления intent.
Черновик, вопрос и ответ восстанавливаются в той же вкладке; переход в другой проект
не применяет поздний ответ к его форме. При повреждении/недоступности хранения новые
действия не маскируются как выполненные. «Начать заново» закрывает уточнение без Git-действий.
Подтверждённый `Failed` также сохраняется и показывается после reload. Вопрос и ошибка
без Git mutation не вызывают обновления каталога, которое могло бы пересоздать диалог;
только успешное создание обновляет список worktree.

## Контракт ИИ и Git

### Проверка и восстановление после неудачного checkout

В диалоге показывается один блок «Создание не подтверждено»; длинная исходная ошибка
свёрнута в технические сведения. При закрытом диалоге остаётся компактная «Открыть проверку».
Проверка известного Unknown — GET, без повторного input модели:
`GET /api/plugins/git-worktrees/projects/<projectId>/creations/<originalRequestId>`.
Ответ: `receipt`, `canRecover`, `reason`, необязательный `recoveryRequestId` и
`creation: {directory, branch, startCommit, state}`. Ответ не разрешает автоматическое действие.

Если прежняя ветка не изменилась, а папки и регистрации нет, пользователь явно
подтверждает «Восстановить исходное создание». POST на тот же путь с `/recover`
принимает `{requestId: <отдельный RecoveryRequestId>}`. UI сохраняет его до отправки.
Работают project/origin/idle gates и обязательные module-level проверки;
оригинальная plugin-квитанция Unknown не переписывается. Только durable module
Completed позволяет GET/exact replay вернуть подтверждённый Created с `recovered:true`;
у него `baseRef:null`, SHA/ветка берутся из исходного module intent, не угадываются.

При неизвестном исходе восстановления не создавать новый ID и не повторять native Git:
использовать проверку исходного запроса и сохранённые ID. Возможность принадлежит
человеческому UI; read-only planning/commit/review агентам новые права не выдаются.
Полный контракт safety/audit — [GitWorkspaces](git-workspaces-module.md).

HTTP/Chrome regression с собственными seeded Uncertain intent и ветками:
`CreationRecoveryChecks.cs`, `worktree-ai-browser.mjs`. Ни одна test fixture
не восстанавливает worktree пользовательского проекта.

Финальная source regression24.11.2026:
`artifacts/plugin-workflow/73a5dfbf969e4d72b4e10ca364aeed68/`, standalone
`artifacts/git-creation-recovery/1c897102946148e0a8b3cb4b5f47bc62/`.
Проверены native Windows long checkout, explicit recovery/cancel/reload,
сохранение Unknown JSON и оригинальной module identity, no upstream/replay guards.

## Контракт планирования

SDK `IPluginWorktreePlanningAgent.PlanAsync` — отдельная capability, не переиспользование
commit-message контракта. SessionManagement регистрирует deny-all чат в canonical checkout
с исходным native `metadata.ainbox.createdBy=todograph`. `PluginTextAgent.WorktreeContract`
под entry `plugin-worktree-plan` передаётся и читается обратно **до первого input**;
при восстановлении проверяются тот же контракт, deny-all, отсутствие tools/foreign input.
Commit proposal/all-commit contracts и fingerprints не изменены.

Модель возвращает строго `question` либо `create` с полями
`baseRef`, `startCommit`, `branch`, `directoryName`, `reason`. Неожиданные/повторные
поля, ref/SHA вне снимка и небезопасные имена отклоняются. Перед созданием refs,
worktree inventory и содержимое правил перечитываются; изменение блокирует применение.
Git выполняет прежний `IGitWorkspaceCreator` с точным SHA, native intent/lease/evidence,
`--no-track`, проверкой ветки/HEAD/чистоты и отсутствия upstream. Существующая ветка,
папка или её данные не присваиваются. Ошибки после начала creator считаются Unknown,
без автоматического rollback/reset/stash/prune или удаления чужих lock-файлов.

## Проверки

Из корня, под общей блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkflowSmoke -- --worktree-ai-only --browser }'
```

Реальные Git/HTTP/published DLL fixture, production adapter wire и видимый развёрнутый
Google Chrome (`--start-maximized`, `viewport:null`); дополнительно физически узкое окно
и125% шрифты. Сценарий: прелоадер/доступность/reduced motion, модель/режим, потерянный
ответ и exact replay, вопрос/reload/ответ, feature parent, ошибка и ручное создание.
Скрипт: `tests/PluginWorkflowSmoke/worktree-ai-browser.mjs`.
Артефакты: `artifacts/plugin-workflow/<fixture-id>/worktree-ai-*.json`, PNG.

`--worktree-ai-real` вместо `--worktree-ai-only --browser` проверяет живую выбранную
в native host модель в собственном isolated Git fixture; явный `--model provider/model`
выбирает модель **этой проверки**, не меняет default и не является автоматическим fallback.
Пользовательские репозитории не изменяются. Scripted fixture не выдаётся за проверку живой модели.

После штатного полного обновления: `node tests/PluginWorkflowSmoke/worktree-ai-installed.mjs`
внутри `invoke-verify.ps1`. Скрипт открывает установленный диалог в видимом Chrome,
читает живой каталог моделей, проверяет сохранение черновика/профиля и ручной раздел;
все API writes блокируются, HEAD/index/refs/config/worktree inventory сравниваются до/после.
При необходимости передайте ему явный GUID уже зарегистрированного проекта первым
аргументом; без него выбирается текущий cwd. Автоматической регистрации/fallback нет.
Он **не** создаёт тестовый worktree в пользовательском репозитории. Результат:
`artifacts/ai-worktree-installed/result.json` и `installed-worktree-ai.png`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'node tests/PluginWorkflowSmoke/worktree-ai-installed.mjs'
```

Проверено24.11.2026: isolated HTTP/Git + visible Chrome —
`artifacts/plugin-workflow/cb4d3620386d4774b72ea1b08a796a92/`; live
`openai/gpt-6.1-sol` (по отдельному разрешению, default не менялся) —
`artifacts/plugin-workflow/09a0a2dda1e94b63a7938d48f27e6b6e/`; регрессия
all-worktree commit — `artifacts/plugin-workflow/b79bab4e7fa24f21a4cde7ca021ae2f2/`.
После полного обновления установленный UI проверен read-only на зарегистрированном
ServiceManagement, без API writes и изменений native Git. Успешное создание с живой
моделью проверялось только в собственном isolated fixture, не в рабочем репозитории.
