# TodoGraph: архитектурный аудит по AI Dev Live 2026

Дата: 2026-11-13. Статус: **исследование и предложение, не разрешение на реализацию**.

## Резюме

TodoGraph уже имеет подходящую основу: отдельные сессии выполнений, неизменяемые редакции документов, снимки определений, серверную проверку approval-переходов, историю, восстановление и управляемый запуск приложения задачи. Переписывать оркестратор или вводить параллельный DAG не нужно.

Главный пробел — **разрыв между утверждением агента и фактом технического исполнения**. Для обычных этапов сервер проверяет форму результата, допустимость маршрута и нужное действие пользователя, но не устанавливает, действительно ли прошли проверки на указанном коде. QA получает отдельный чат, однако получает и самооценки предыдущих этапов; права инструментов не разделены по ролям.

Рекомендуемый MVP: последовательные независимые QA-сессии, закреплённый приёмочный набор, узкие технические полномочия, контролируемая операция проверки и обязательный серверный evidence-gate для выбранных переходов. Не создавать новую платформу: использовать SQLite, артефакты, историю и существующий session transport/client-MCP.

**Важное ограничение:** deny-all инструментов и проверка хешей не являются OS-песочницей для произвольного кода проекта. MVP нельзя объявлять обеспечивающим техническую независимость, если Developer или исполняемый им код всё ещё может менять защищённые тесты, хранилище результатов либо вызывать управляющие API в обход capability. Способ закрытия этой границы — первый короткий Spike и отдельное архитектурное согласование.

## Границы и метод

- Исследована **рабочая копия**, включая незакоммиченные файлы. HEAD: `6aeb59b6c619b2a3becd850bd4ffc4a6914d96e5` от 2026-11-02. HEAD не идентифицирует всё прочитанное содержимое; это не полный аудит безопасности всех зависимостей/плагинов.
- В копии уже много параллельных изменений; они не изменялись. Это не аудит конкретного установленного бинарника или фактической версии процесса в пользовательской БД.
- Прослежены пути: шаблон → загрузчик → снимок → worker → OpenCode V2 transport → разбор ответа → доменные переходы → сохранение; отдельно launch, материалы, review и feedback.
- «Факт» ниже означает проверенный исходный код. Наличие smoke-исходника отмечено отдельно от его запуска. Отсутствие механизма установлено в проверенных моделях и путях исполнения, а не только поиском слова.
- Сопоставлены официальные V2 [Permissions](https://opencode.ai/docs/permissions), [Policies](https://opencode.ai/docs/policies), [API](https://opencode.ai/docs/api). Документация показывает доступный контракт, но не доказывает поведение установленной версии; это требует экспериментальной проверки.
- История реальных задач, цены провайдера, покрытие тестами пользовательских проектов и качество фактического исполнения моделей на выборке **не измерялись**. Выводов о проценте ускорения/экономии нет.
- Название AI Dev Live 2026 используется как рамка требований из запроса; содержание внешних выступлений отдельно не верифицировалось.

# A. Текущее состояние

## A1. Карта проверенных механизмов

Ссылки ниже относительны этому документу. Идентификаторы S01–S20 используются в таблицах и плане.

| ID | Исходник / символ | Подтверждённое поведение |
| --- | --- | --- |
| S01 | [AppHost/Program.cs](../src/AppHost/Program.cs), [TodoGraphModule](../src/TodoGraph.Api/TodoGraphModule.cs), [границы модулей](../src/Modules/README.md) | Внешний host соединяет TodoGraph и SessionManagement через контракты. TodoGraph владеет задачами/процессом; SessionManagement — реестром чатов и native transport. |
| S02 | [ProcessTemplateLoader.Create](../src/TodoGraph.Infrastructure/Persistence/ProcessTemplateLoader.cs), [default-development.json](../src/TodoGraph.Infrastructure/Persistence/Templates/default-development.json), [BuiltInDefaultProcessSeeder.SeedAsync](../src/TodoGraph.Infrastructure/Persistence/BuiltInDefaultProcessSeeder.cs) | Шаблон задаёт инструкции, модели, критерии и маршруты. В прочитанной версии 37 этапов, 37 профилей model/variant и 8 `requiresApproval`-этапов. Seeder сохраняет редактируемое определение после разовой конверсии legacy-ролей; новый JSON не подменяет автоматически процесс установленной системы. |
| S03 | [ProcessStageSnapshot.Create/Rehydrate](../src/TodoGraph.Domain/Processes/ProcessStageSnapshot.cs), [ProcessSnapshot](../src/TodoGraph.Domain/Processes/ProcessSnapshot.cs), [EfProcessRepository.SaveChangesAsync](../src/TodoGraph.Infrastructure/Persistence/Repositories/EfProcessRepository.cs) | Хеш охватывает содержимое этапа, модель/вариант, критерий и workflow. Версии определения имеют origin/summary/session/time. Снимок запуска хранит фактические этапы, но не отдельное поле номера revision каталога. Хеш этапа — не SHA проверяемого кода. |
| S04 | [OpenCodeProcessRunWorker.ProcessRunAsync](../src/TodoGraph.Api/OpenCode/OpenCodeProcessRunWorker.cs), строки 159–248; [ProcessRun.SetOpenCodeChat](../src/TodoGraph.Domain/Processes/ProcessRun.cs) | На каждое execution создаётся отдельный чат; его ID сохраняется до работы, directory берётся из handoff. Внутри запуска повторное использование одного session ID для разных execution запрещено. Один run идёт последовательно; до четырёх задач могут выполняться независимо. |
| S05 | [OpenCodeSessionClient.CreateStageExecutionSessionAsync, AddTaskLogContextAsync, FormatTaskContext](../src/TodoGraph.Api/OpenCode/OpenCodeSessionClient.cs), строки 480–554, 1022–1095 | Новый чат не является fork предыдущего. В него передаются исходный запрос, refined description, полный журнал текущего run, последние conclusions/assessments, актуальные Markdown и комментарии. Прямой импорт developer reasoning/transcript не выполняется, но импорт его самооценок выполняется. |
| S06 | [OpenCodeSessionClient.SubmitStagePromptAsync, RequestStageResultAsync](../src/TodoGraph.Api/OpenCode/OpenCodeSessionClient.cs), строки 613–651; [OpenCodeV2ProtocolHandler.SessionCreatePayload/SendAsync](../src/Modules/SessionManagement/OpenCode/OpenCodeV2ProtocolHandler.cs), строки 141–173, 302–330; [ChatSessions](../src/Modules/SessionManagement/ChatSessions.cs) | Обычный stage-create передаёт title/model/directory, без собственной permissions-политики и agent-профиля. Registered native-create сохраняет переданный payload, не добавляет deny-all. Deny-all публичного `/api/chats` — другой путь и не защищает автоматически stage worker. Запрет инструментов при форматировании результата обычного этапа задан текстом, не отдельным техническим переключением. |
| S07 | [ProcessRun.Workflow.SubmitStageAction/ValidateStageDecision](../src/TodoGraph.Domain/Processes/ProcessRun.Workflow.cs), строки 87–111, 132–161; [CompleteCurrentStage](../src/TodoGraph.Domain/Processes/ProcessRun.cs), строки 532–605; [ProcessRunHandler.ContinueAsync](../src/TodoGraph.Application/Processes/ProcessRunHandler.cs) | Сервер проверяет run/execution/interaction, поля, актуальные ID всех Markdown, известный маршрут и согласованность `passed`/`requiresCompletion`. Для approval-success нужно реальное записанное `IsApproval`, актуальные редакции и отсутствие новых artifacts в том же ответе. Исполнение технической проверки здесь не проверяется. |
| S08 | [ProcessArtifact](../src/TodoGraph.Domain/Processes/ProcessArtifact.cs), [ProcessRun.Documents](../src/TodoGraph.Domain/Processes/ProcessRun.Documents.cs), [ProcessRunRecords](../src/TodoGraph.Infrastructure/Persistence/Entities/ProcessRunRecords.cs) | Есть source IDs, execution, тип, timestamps, цепочки замен и наследования; главные документы единичны по purpose. Markdown создаётся из результата агента и получает `Processed`: это статус обработки артефакта, не свидетельство PASS. Нет структурированной записи test-run с code SHA/exit code/freshness. |
| S09 | [ArtifactReviewHandler](../src/TodoGraph.Application/Processes/ArtifactReviewHandler.cs), [ReviewArtifactDetails](../src/TodoGraph.Domain/Processes/ReviewArtifactDetails.cs), [PrepareDocuments](../src/TodoGraph.Domain/Processes/ProcessRun.Documents.cs) | Замечания связаны с точной редакцией/цитатой. Host создаёт ReviewFeedback; ответы содержат commentId/outcome/explanation/evidence/prevention. Неизвестные ID не принимаются, предыдущие ответы сохраняются. `Evidence` — пока строка агента; исходная находка не имеет обязательных severity/confidence/reproduction. |
| S10 | [TaskApplicationRuntime](../src/TodoGraph.Api/Applications/TaskApplicationRuntime.cs), [ApplicationEndpoints](../src/TodoGraph.Api/Endpoints/ApplicationEndpoints.cs), [WindowsApplicationProcess](../src/TodoGraph.Api/Applications/WindowsApplicationProcess.cs) | Task-scoped запуск использует сохранённый профиль, worktree, Job Object и ownership портов/PID. Повторный start живого экземпляра идемпотентен; stop относится к своим процессам. Проверяется loopback. `Running` вычисляется по процессам/TCP, не HTTP. Job Object ограничивает lifetime, а не файловые/сетевые права. |
| S11 | [ApplicationProfileStore.Read/Write/Fingerprint](../src/TodoGraph.Api/Applications/ApplicationProfileStore.cs), [TaskApplicationAgentAccess](../src/TodoGraph.Api/Applications/TaskApplicationAgentAccess.cs), [ApplicationModels](../src/TodoGraph.Api/Applications/ApplicationModels.cs) | Реальное содержимое `.ps1` участвует в версии профиля, выбор manifest атомарен. Агенту передают конкретные status/start/stop URL и инструкцию не обходить профиль. Runtime status содержит observed time, exit code, короткий хвост output; это не долговечный verification-run. |
| S12 | [TaskMaterialsReader](../src/TodoGraph.Api/Materials/TaskMaterialsReader.cs), [TaskMaterialsOpenCode](../src/TodoGraph.Api/Materials/TaskMaterialsOpenCode.cs), [Task materials API](task-materials-api.md) | Read-only каталог и выгрузка DB-артефактов/истории/определений/связанных native sessions, messages и finite durable events. Есть ownership и явные gaps. Native usage/tools доступны как источник аудита, без отдельного аналитического реестра результатов тестов. |
| S13 | [MaterialSnapshotCollector](../src/TodoGraph.Api/Materials/MaterialSnapshotCollector.cs), [MaterialSnapshotStore](../src/TodoGraph.Api/Materials/MaterialSnapshotStore.cs), [MaterialArchiveCoordinator](../src/TodoGraph.Api/Materials/MaterialArchiveCoordinator.cs) | Устойчивая очередь, complete/partial/failed/outdated, SHA-256 файлов и ZIP. Перед cleanup проверяются сохранённая копия, состав/updated живых sessions и отсутствие активности. Не скачиваются произвольные screenshot/trace/runtime-файлы по путям из tool-output. Актуальность архива — не актуальность тестов относительно кода. |
| S14 | [EfProcessRunRepository.SaveCoreAsync](../src/TodoGraph.Infrastructure/Persistence/Repositories/EfProcessRunRepository.cs), [OpenCodeProcessRunWorker.Recovery](../src/TodoGraph.Api/OpenCode/OpenCodeProcessRunWorker.Recovery.cs), [ProcessRun.Workflow](../src/TodoGraph.Domain/Processes/ProcessRun.Workflow.cs) | Транзакционное сохранение, защита stop/resume ABA, корреляция поздних ответов execution/session/continuation, восстановление сообщений по ID. Это хорошая основа, но не универсальная гарантия exactly-once всех внешних побочных эффектов. |
| S15 | [EfTaskTimelineReader](../src/TodoGraph.Infrastructure/Persistence/Repositories/EfTaskTimelineReader.cs), [EfProcessRunRepository.Timing](../src/TodoGraph.Infrastructure/Persistence/Repositories/EfProcessRunRepository.Timing.cs), [ProcessRunLogEntry](../src/TodoGraph.Domain/Processes/ProcessRunLogEntry.cs) | Раздельное processing/waiting и unknown historical timing; полная история всех запусков доступна финальному этапу. Processing — время состояния orchestration, включая ожидание технического исполнения, не точное CPU/LLM-active время. У каждой log-записи нет timestamp; есть sequence. |
| S16 | [ProcessFeedbackCoordinator](../src/TodoGraph.Api/Feedback/ProcessFeedbackCoordinator.cs), [ProcessFeedbackContracts](../src/TodoGraph.Api/Feedback/ProcessFeedbackContracts.cs), [process-feedback.md](process-feedback.md) | Отдельные coordinator/executor sessions, durable задания/поколения, остановка, stale guards и версия процесса. Coordinator может применить сохранённый draft как новую revision транзакционно с решением; это не отдельное человеческое принятие каждой правки. Для неоднозначных правил предусмотрена пауза. |
| S17 | [OpenCodeProcessFeedbackDraftAgent](../src/TodoGraph.Api/Feedback/OpenCodeProcessFeedbackDraftAgent.cs), [ProcessFeedbackDrafts](../src/TodoGraph.Api/Feedback/ProcessFeedbackDrafts.cs), [ProcessFeedbackDraftMcp](../src/TodoGraph.Api/Feedback/ProcessFeedbackDraftMcp.cs) | Реально существующий узкий capability-пример: deny-all, разрешены draft_read/find/edit и execute; writer object привязан к process/session/generation/base revision. Проверяется native caller metadata и серверные fences. Авторитетен сохранённый draft, не текст рабочего ответа. |
| S18 | [OpenCodeProcessAuthoringClient](../src/TodoGraph.Api/OpenCode/OpenCodeProcessAuthoringClient.cs), [OpenCodeProcessRefreshClient](../src/TodoGraph.Api/OpenCode/OpenCodeProcessRefreshClient.cs) | Отдельные служебные сессии уже используют deny-all. Большой refresh раскладывает evidence-context по bounded child chats. Это модельные интерпретации истории, не независимое свидетельство test execution. |
| S19 | [invoke-verify.ps1](../scripts/invoke-verify.ps1), [workspace-lock.ps1](../scripts/workspace-lock.ps1), [AGENTS.md](../AGENTS.md) | Сборки/тесты этой копии сериализованы FIFO-блокировкой с SessionId и exit code. Wrapper принимает произвольный PowerShell Command; он не ограничитель полномочий и не task evidence registry. Правило относится к этому репозиторию, не автоматически ко всем проектам TodoGraph. |
| S20 | [ProjectTask](../src/TodoGraph.Domain/Projects/ProjectTask.cs), [GitLabReviewSnapshotWorker](../src/TodoGraph.Api/OpenCode/GitLabReviewSnapshotWorker.cs), S01–S02 | InitialDescription сохраняется при работе процесса, но может изменяться вместе с редактированием задачи до запуска. Текущий стандартный процесс использует навыки/инструменты агента для Git/GitLab; legacy snapshot-worker есть в дереве, но не зарегистрирован hosted service в TodoGraphModule. Наличие класса/таблиц не означает действующий независимый GitLab verifier. |

## A2. Матрица покрытия рекомендаций

Статусы применены к конкретной возможности, не к названию раздела целиком. «Отсутствует» не означает, что отсутствует полезная соседняя инфраструктура.

| Рекомендация | Состояние | Доказательство | Ограничение / риск | Предлагаемое изменение |
| --- | --- | --- | --- | --- |
| Отдельные последовательные Developer/QA-сессии | **Полностью реализован механизм отдельных stage sessions** | S04–S05; ui-test, verify, post-review-test в S02 | Нет гарантированного semantic QA-профиля | Назначить QA-policy и QA-context выбранным этапам, не создавать scheduler |
| Независимый вход QA из принятых требований | **Частично** | S05 | QA получает conclusions/assessments разработчика и EngineeringDecisions; формируется confirmation bias | Отдельная проекция: original request, принятые requirements/acceptance IDs, условия среды; dev-report только дополнительное непроверенное объяснение после первого прогона |
| Запрет QA исправлять приложение / ослаблять тесты | **Отсутствует технически** | S06–S07; запреты есть в S02 | Все обычные этапы используют внешнюю effective policy без ролевого ограничения | Deny-all + test-only writer + controlled verifier; пересмотр assertions отдельной процедурой |
| Защита приёмочных тестов от Developer | **Отсутствует технически** | S06, S08; S02 требует хранить тесты в проверяемом проекте | Ветка/worktree и инструкция не являются ACL | Закреплённый immutable suite, запрет его редактирования через capability и защита от исполняемых команд |
| Исполняемые Playwright и повтор после review | **Частично** | S02: ui-test/post-review-test; tests/UiScenarioRepositorySmoke | Предписано сохранить, согласовать и запустить; сервер не проверяет наличие/исполнение файла | Сохранить правила/скрипты, добавить operation receipt и структурированные результаты |
| Приёмочные сценарии до реализации | **Частично** | S02: сценарии в Discussion.md и проверки в LayerChanges.md | Исполняемый UI-набор создаётся после реализации/compatibility; до согласования UI-плана шаблон запрещает писать скрипт | После согласования требований согласовать применимые сценарии и поручить QA подготовку; не ломать существующее требование согласования списка |
| Интегратор сопоставляет требования/код/проверки | **Частично** | S02: verify/artifact-review/integration; S07 | Интеграция с main и тестовая корректность — разные условия; оба пока в оценке агента | Read-only integrator + deterministic evidence gate; не принимать один положительный agent-report |
| Структурированный Evidence Registry | **Частично по инфраструктуре, отсутствует как trusted test-run** | S08, S12–S13 | Есть документы, tools/events, hashes архивов; нет test operation identity и freshness key | Один тип evidence-артефакта и минимальная таблица verification operations |
| PASS от контролируемого исполнителя | **Реализовано иначе для launch, отсутствует для test-gates** | S10–S11, S07 | Реальные process/TCP данные не доказывают тест/HTTP; JSON модели может пройти критерий без исполнения | Нормализованный receipt от executor, не editable поля stage JSON |
| Обнаружение устаревших тестовых результатов | **Частично в инструкциях; технического gate нет** | S02: ApiHostReadiness/PostReviewTestResults; S03/S13 | Stage hash, профиль и snapshot outdated покрывают другие виды свежести | Составной fingerprint кода/тестов/требований/среды + проверка непосредственно на переходе |
| Research/Developer/QA/Reviewer/Integrator полномочия | **Частично** | S06; реальные deny-all S17–S18 | `ProcessStageRole` — legacy бизнес-роли, model/variant — не права | Отдельный capability profile в definition/snapshot, не переиспользовать enum legacy-ролей как песочницу |
| Ограничения инструментов, путей и побочных эффектов | **Реализовано иначе в feedback, отсутствует для обычных stage profiles** | S17 против S06 | Разрешённый shell/MCP/subagent может обойти edit-path rules | Переиспользовать writer binding и минимальные typed operations, закрыть escape-пути |
| Недоверенные данные отделены от инструкций | **Частично** | S05, S17–S18 | Есть метки task data и отдельные instruction entries; это не делает модель невосприимчивой к injection | Меньше контекста, явные source/type/authority, реальные capability-ограничения; отказ по умолчанию |
| Пользовательские approval и опасные операции | **Полностью для configured approval-переходов; частично для действий инструментов** | S07; S02/S06/S10 | Подлинность действия проверяется в рамках доверенного локального клиента, не отдельного security principal; commit/push/launch правила частично инструкционные | Сохранить семантику; агенту не давать прямой доступ к continue/permission-reply/publish API |
| Spike | **Реализовано иначе на уровне строительных блоков** | S02–S03, S08, S18 | Нет отдельной сущности/стандартного контракта результата эксперимента | Необязательная ветка/этап и Supporting-секция с 7 полями; отдельная таблица не нужна |
| Light/Standard/Strict | **Частично** | S02: skips, дополнительные critique только при существенных изменениях; S03 | Стандарт всё ещё включает послойные человеческие согласования/коммиты и GitLab | Один policy-based процесс, сначала обоснованный risk-mode; изменение числа согласований отдельно согласовать |
| Provenance редакций и решений | **Полностью для происхождения документа; частично для истинности утверждений** | S03, S08–S09, S12 | Нет связей requirement → assertion/test → evidence, классификации знания и автоматической транзитивной свежести | Небольшие typed refs поверх IDs; не knowledge graph |
| Структурированные code-review findings | **Частично** | S09 | Есть разрешение замечаний; нет обязательных kind/severity/reproduction/code range | Расширить метаданные исходного finding, не путать уверенность с критичностью |
| Оценка качества review по исходам | **Частично** | S09: Planned/Addressed/Rejected/NeedsClarification | Исход назначает агент; нет отдельного подтверждено/неактуально и adjudicator | Человеческое/интеграторское подтверждение результата и link на исправление/evidence; не счётчик замечаний |
| Метрики времени/возвратов | **Частично** | S14–S15 | State time не LLM-active; исторические gaps; log без timestamps | Read-only расчёт с coverage и известными границами; сначала без новой телеметрической платформы |
| PASS rate, flaky, стоимость, escaped defects | **Частично по сырым источникам, агрегатов нет** | S12/S15, отсутствие test-run модели S08 | Нет нормализованных test IDs/fingerprints, надёжных цен и defect links | Сначала evidence; стоимость nullable, flaky только по сопоставимым повторам; явные defect refs |
| Сравнение версий процесса | **Частично** | S03/S12/S15 | Сохраняется содержимое run, но нет полного набора complexity/risk/confounders и точного revision ID в run snapshot | Definition fingerprint + будущие risk/scope labels; сопоставимые cohorts, не причинный вывод |
| Выявление повторяющихся проблем и улучшение процесса | **Уже реализовано иначе, частично относительно целевой надёжности** | S16–S17; review-analysis S02 | Есть coordinator и очередь, нет автоматического доказательного replay до apply и межзадачной статистической оценки | Добавить regression fixtures/evidence к существующему draft-review; не ещё один координатор |
| Автоизменение глобальных skills | **Не требуется / не следует включать** | S16–S17 редактируют определение процесса, не global skills | Глобальные изменения затрагивают чужие задачи и права | Только предложение diff + отдельное согласование и проверка |
| Параллельный граф исполнения | **Не требуется для MVP** | S04 | Перекрытие QA/dev не решает доверие и создаёт гонки snapshots | Оставить последовательные этапы; независимость важнее параллельности |

## A3. Что уже защищено кодом, а что только предписано

**Детерминированные инварианты:** допустимость workflow, `passed` для success/revision, точные версии Markdown при approval, недопустимость выдачи новых редакций как уже одобренных, связь комментария с редакцией, история запусков и многие stale/recovery fences.

Снимки не меняются от редактирования каталога. Есть явное исключение: [ProcessRun.ChangeStageModel](../src/TodoGraph.Domain/Processes/ProcessRun.Workflow.cs), строки 19–33, позволяет пользователю заменить недоступную модель текущего blocked-этапа внутри snapshot той же задачи, сохраняя чат и журнал смены. Поэтому в будущем receipt нужно фиксировать фактическую модель/политику исполнения на момент операции, а не выводить их только из последнего состояния snapshot.

**Предписания агенту:** проверить actual SHA и MR ownership, реально запустить Playwright/API, не ослаблять assertions, не исправлять приложение на проверке, не делать push, использовать launch API и согласованный план, считать evidence устаревшим при изменении входов.

**Наблюдения host:** native session/message/status, PID/Job/port/exit launch-процесса, timestamp/hash архива. Они достовернее prose, но относятся к своей операции. Успех tool-call также не означает, что содержащаяся внутри него команда теста была успешна или вообще запускала нужные assertions.

# B. Gap Analysis

## B1. Основные пробелы по приоритету

1. **P0: self-attested completion.** В S07 сервер принимает переданный `StageDecision`, не запрашивая результат тестового исполнителя. Непустая причина, `passed:true` и допустимый success-route достаточны для технического критерия без approval. Это факт пути исполнения; в аудите не утверждается, что модель действительно подделывала результаты в пользовательских задачах.
2. **P0: разные sessions, общие полномочия.** S06 не передаёт capability-профиль для ordinary stage. Effective права зависят от OpenCode config/agent/saved permissions; их фактический состав здесь не снимался. Независимые credentials или ограниченные OS identities отсутствуют в этой модели.
3. **P0: зависимость QA от dev narration.** S05 переносит самооценки в QA. История полезна интегратору/ретроспективе, но не должна быть эталоном независимой первой проверки.
4. **P0: нет protected acceptance baseline.** Сохранение теста в репозитории повышает воспроизводимость, но не запрещает разработчику менять ожидания. Даже тестовый SHA без закреплённого ожидаемого suite/version не решает проблему.
5. **P0: свежесть разных объектов смешивается.** Stage hash, version launch profile, archive hash и `outdated` имеют смысл, но не подтверждают, что тест относится к текущему содержимому кода/зависимостей/конфигурации и текущей версии требований.
6. **P1: approval списка UI-тестов сейчас в основном процедурное.** В шаблоне ui-test нет `requiresApproval`/approval-actions, хотя инструкция требует явное согласование текущего UiTestPlan. Его нельзя приравнивать к exact-version серверной защите S07. Новую техническую привязку нужно вводить без отмены самого согласования.
7. **P1: incomplete review taxonomy/traceability.** Уже есть сильный per-comment resolution; не хватает структуры самой находки, code location, epistemic status и независимого результата разбирательства.
8. **P1/P2: самоулучшение умеет публиковать определение, но не доказывает его поведенческий эффект.** В S16 coordinator проверяет draft и публикует revision; структурный validator не является replay регрессий. Не следует объявлять весь этот контур отсутствующим или без согласования переделывать его полномочия.

## B2. Какие исходные предположения не подтвердились

- «QA надо сначала научить создавать отдельные чаты» — нет, S04 уже делает это для всех этапов.
- «Нет исполняемых UI-проверок в процессе» — предписание есть, включая согласование, сохранённые файлы, реальные assertions, диагностику, повтор после review. Нет независимого технического подтверждения соблюдения.
- «Завершение любого этапа целиком доверено модели» — нет, approval и допустимые маршруты реально проверяются. Но содержательная истинность технического `passed` доверена.
- «Нужны новое хранилище и event bus» — нет, уже есть DB/history/material archive. Не хватает схемы операции и доверенной границы записи.
- «Во всём TodoGraph ограничения только в промпте» — нет: deny-all и узкий writer уже существуют в служебных сессиях/feedback.
- «Нужен отдельный механизм запуска стенда» — нет, S10–S11 уже решают orchestration/lifetime/ownership; readiness/test receipts следует надстроить.
- «Стандарт всегда выполняет все слои и две критики» — нет: маршруты пропускают неприменимые слои, второй critique условен. Тем не менее 37 configured stages — подтверждённая сложность, не число обязательных выполнений каждой задачи.
- «Финальный этап всегда сам меняет процесс» — текущий шаблон передаёт feedback координатору. README содержит прежнее описание прямого применения; runtime определяет сохранённый snapshot, не README и не свежий template JSON.
- «GitLab snapshot в БД — независимый факт внешнего API» — legacy-снимок формируется через LLM, а worker не подключён в текущем module registration. Для trusted CI/MR evidence нужен проверяемый adapter, не переименование старого JSON.

## B3. Неизвестное и проверка дорогих предположений

| Неизвестное | Почему важно | Как подтвердить до реализации |
| --- | --- | --- |
| Приоритет session permissions относительно selected agent, saved approvals, смены модели/агента и subagents в установленной V2 | Нельзя обещать запрет, который можно обойти | Изолированные adversarial fixtures на native сервисе; фиксировать версию, effective правила и результат каждого запрещённого вызова |
| Можно ли запретить stage-agent доступ к собственным config/service credentials, TodoGraph control API и protected storage через все tools | Иначе агент способен расширить себе права или сформировать human action | Матрица escape-путей: read/edit/shell/execute/MCP/subagent/webfetch/session tools и вызовы из тестового кода |
| Достаточен ли минимальный local executor под ограниченной Windows identity/token для нужных проектов и видимого Chrome | Исполняемый npm/MSBuild/Playwright код сам способен писать файлы/обращаться в сеть | Малый Spike в disposable проекте: разрешённые outputs/browser и отказ записи в suite/host DB, отказ control API; без чтения пользовательских секретов |
| Как связать обслуживаемый HTTP instance с проверяемыми binaries/content | HEAD не доказывает, какой build запущен | Controlled start receipt: build fingerprint, profile version, instance ID, readiness; отдельный fixture подменённого старого процесса |
| Какие проверки действительно нужны проектам и насколько дороги | Нельзя универсально выбрать Playwright/.NET и выдумать стоимость | Первый пилот: один UI и один API сценарий; затем несколько сопоставимых задач, без массовой миграции |

# C. Приоритеты и цена изменений

Оценки качественные, без вымышленных сроков и денежных сумм. Н/С/В — низкая/средняя/высокая. «OpenCode: нет*» означает интеграцию через существующий V2 API/client-MCP с обязательным capability Spike, а не доказанную отсутствие всех проблем.

| Кандидат | Польза | Сложность | Регрессии | Совместимость | Изменения OpenCode | Новые сущности/инфраструктура | Приоритет |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Независимый QA-context и последовательная test preparation | В | С | С | Opt-in snapshot, старые runs без изменений | Нет* | context policy + suite metadata; новый сервис не нужен | P0 |
| Capability profiles, protected suite, escape-тесты | В, основа остальных гарантий | В | В | Только новый профиль/явный refresh; legacy явно помечен | Нет*; если нет enforceable границы — отдельное решение | Узкие bindings; возможно restricted local worker, необходимость подтвердить | P0 |
| Controlled verification operation + receipt | В | С/В | С/В | Additive таблица/артефакт | Нет*: executor как доверенный tool adapter, OpenCode остаётся исполнителем | 1 таблица операций, локальные evidence blobs, 1–2 runner adapters | P0 |
| Freshness и серверный completion-gate | В | С | В при ошибочном stale/PASS | Только явно включённые gates; нельзя задним числом объявлять legacy PASS | Нет | Typed gate metadata + evaluation log, без policy engine DSL | P0 |
| Exact-version approval приёмочного набора | В | С | С | Переиспользовать существующее человеческое согласование, не отменять | Нет | Ссылки на existing approval IDs + suite hash | P0/P1 |
| Необязательный Spike | С/В при дорогой неопределённости | Н | Н | Additive Supporting artifact/branch | Нет | 0 новых таблиц/сервисов | P1 |
| Light/Standard/Strict в одном определении | С/В | С | С/В: пропущенные проверки | Выбор записывается; действующие gates не ослаблять автоматически | Нет | Mode/risk metadata, общий граф | P1 после P0 |
| Provenance: typed refs и статус знания | С | С | Н/С | Необязательные поля с честным Unknown для истории | Нет | JSON metadata, 0 graph DB | P1 |
| Review finding schema и adjudication | С | С | Н/С | Существующие comments/resolutions читаются как legacy | Нет | Расширение существующих метаданных | P1 |
| Метрики/cohorts | С | Н сначала, С для нормализации | Н | Read-only анализ, null/gaps | Нет | Сначала запросы/выгрузка, без OLAP | P2 |
| Replay перед применением process/skill improvement | С/В | С | С | Сначала рекомендательный контур; изменение auto-apply отдельно | Нет* | Fixtures + ссылки на evidence, без нового coordinator | P2 |
| Параллельный DAG, отдельная evidence platform, knowledge graph | Не доказана для первого шага | В | В | Дорогая миграция | Возможно | Много | Отложить |

# D. Минимальный MVP

## D1. Что считать минимальным результатом

На одной новой opt-in задаче:

1. После действительного согласования требований QA в отдельной сессии получает **согласованные требования и критерии**, не development transcript/conclusions.
2. QA готовит конечный исполняемый приёмочный набор. Список UI-тестов согласуется до написания/запуска по действующим правилам; согласование привязано к точной редакции плана и suite-политике. Набор закрепляется host; изменение ожиданий — новая версия, rationale и согласование, не тихая правка.
3. Developer меняет приложение и свои unit-тесты, но не protected suite. Локальные self-checks сохраняются отдельно и не заменяют QA evidence.
4. После реализации новая QA-execution проверяет неизменяемый code snapshot закреплённым suite. Доступны только подготовка/чтение тестов и контролируемый запуск; app source изменять нельзя. Ошибка возвращает defect, а не автоматически выдаёт право чинить приложение.
5. Контролируемый исполнитель возвращает receipt. Модель может объяснить результат и предложить переход; записать себе trusted PASS она не может.
6. Интегратор читает requirements → suite → code → results и разбирает несоответствие: дефект приложения, дефект теста или неоднозначность требования. Сервер независимо проверяет evidence-gate.
7. После изменения входов старый PASS остаётся историей, но больше не удовлетворяет gate.

Это последовательный процесс. Сессии QA-preparation и QA-execution могут быть разными обычными этапами; создание «команды автономных агентов» не требуется. QA может читать код для диагностики, но его expected behavior определяется требованиями, а не реализацией.

Ранний набор не обязан полностью запускаться до реализации: baseline может дать ожидаемый FAIL/недоступный сценарий. Это полезное наблюдение, **не успешная приёмка**. Если UI contract ещё не позволяет написать устойчивый locator, сохраняются сценарий/ожидание и явный pending adapter; после реализации дописывается locator без смены семантики и с проверяемым diff.

## D2. Технические профили

Отдельные поля `capabilityProfile`/version и `contextPolicy` должны попасть в definition и run snapshot/hash. Нельзя назначать права по свободному названию этапа, модели или legacy `ProcessStageRole`.

| Профиль | Что разрешено | Что запрещено / особые условия |
| --- | --- | --- |
| Research | Scoped read/search проекта, проверенные read-only diagnostics | Произвольный shell, запись app/tests/config, публикация; диагностическая команда тоже может иметь побочный эффект |
| Developer | Scoped source writer назначенного worktree, собственные unit-тесты, разрешённые build/self-check operations | Protected suite, host DB/evidence/config/credentials, approval/permission-reply API, публикация без существующего отдельного разрешения |
| QA | Read accepted requirements и code snapshot; writer только test-candidate area; verify operation по закреплённому suite | Изменение приложения/launch profile, незаметная смена expectations, произвольный shell/network/MCP, запись receipts |
| Reviewer | Read diff/current docs/results; создание структурированного finding | Правка приложения/тестов, запуск небезопасных команд, подтверждение own PASS/approval |
| Integrator | Read requirements/suite/evidence/diff, предложение допустимого маршрута и adjudication | Синтезирование PASS, человеческое approval, push/merge/retarget без существующих разрешений; state transition применяет host |

**Исполнение ограничений:**

- Начать с deny-all native permissions и явно разрешённых host-bound tools по образцу S17. Не выдавать QA общий `shell`, `subagent`, произвольные MCP или OpenCode-management tools. `execute` допустим только как оболочка уже ограниченных nested tools, что отдельно проверяется.
- Writer нормализует пути, проверяет назначенную root и operation/session/generation; отклоняет traversal, symlink/junction/reparse escape и изменение protected paths. Простого `StartsWith` или имени `tests/` недостаточно.
- Изменение файлов нужно валидировать не только по расширению: tests/package scripts/config/hooks могут выполнять произвольный код. Не разрешать `node *`, `powershell *`, `npm *` как якобы безопасный allowlist.
- Проверки/launch получают **operation ID**, не произвольную команду из LLM. Trusted executor разрешает только согласованные операции/аргументы, фиксирует реальные inputs и side effects.
- Модель не получает writer/receipt credential. Native caller session проверяется вместе с непрозрачным host binding; knowledge of IDs не авторизация.
- При неизвестной/неподдерживаемой политике, смене effective permissions или невозможности изоляции: `Blocked` с конкретной причиной; не fallback к обычному build-agent и не «продолжить по инструкции».
- Действующие human approvals/запрет публикации сохраняются. `ask` для потенциально опасной разрешённой операции — не замена `deny` за пределами профиля. В разрешениях UI нельзя «разрешить всегда» то, что профиль обязан запрещать.

### Граница доверия, которую нельзя скрыть

MCP capability ограничивает обращения **агента к инструменту**. Запущенный тест/build/app — отдельный исполняемый код. Если он работает с теми же OS-правами и может прочитать service credentials, переписать SQLite, protected suite или обратиться к управляющему HTTP API, end-to-end защита отсутствует.

Поэтому предлагаются два явно различаемых уровня:

1. **Контролируемый локальный workflow** для доверенных проектов: технические tool restrictions, host-sealed suite/receipts, immutable input copy и tamper detection. Защищает от обычных ошибок/самовольных tool-действий агента, но не от враждебного кода с правами пользователя. Такой уровень нужно честно показывать в evidence; он не называется полной sandbox independence.
2. **Enforced execution boundary**: ограниченный исполнитель не может писать host DB/registry/suite и читать service credentials, а управляющие API недоступны без host-held capability. Проверить минимальный Windows identity/token + filesystem/network boundary; при непригодности обсудить уже доступный CI или изолированное окружение. Не объявлять Job Object песочницей и не запускать все проверки с правами администратора.

**Рекомендация:** для заявленного P0 MVP принимать только вариант с доказанным ограничением всех разрешённых путей записи/управления. Если Spike подтверждает лишь первый уровень, считать это полезным промежуточным улучшением, но P0 технических полномочий оставить открытым. Глобальные OpenCode policies или новый privileged worker нельзя устанавливать без отдельного решения пользователя.

## D3. Минимальная модель свидетельства

Не универсальная онтология. Достаточно `VerificationOperation` (durable lifecycle) и immutable evidence artifact с typed JSON. Бинарные outputs — рядом с существующими локальными материалами, по проверенным относительным именам и хешам; не новая БД/облачный сервис.

Разделение ответственности сохраняется: TodoGraph задаёт авторизованную операцию, хранит receipt и проверяет переход; OpenCode исполняет её через узкий доверенный tool/adapter. Не нужно переносить разработку, Git или shell-agent в TodoGraph. Отдельный worker с ограниченными OS-правами, если он необходим по E0, — техническая граница этого adapter, а не второй оркестратор.

| Группа | Поля / смысл |
| --- | --- |
| Идентичность | schemaVersion, evidenceId, operationId, projectId, taskId, runId, stageExecutionId, attempt, originatingSessionId |
| Предмет | checkType и стабильный checkId; requirementArtifactId + acceptance section IDs; planArtifactId + реальный approval reference; suite/version/content hash; definition fingerprint |
| Код | repository identity, worktree, **commit SHA**, tree/content fingerprint, dirty state; зависимости/lockfiles/submodules/LFS/untracked inputs при применимости. Первый MVP проще ограничить чистым immutable committed snapshot; dirty = отдельный явно поддержанный fingerprint или Blocked |
| Операция | Доверенный operation profile/version; executable + argv + CWD, а не shell-конкатенация; runner/toolchain versions. Секреты не сохранять |
| Среда | OS/architecture/runtime/browser, конфигурация/feature flags, data fixture version, launch profile hash, application instance/build fingerprint и endpoint identity при runtime; значения секретов не включать |
| Наблюдение | Host-owned start/end timestamps, exitCode nullable, terminal state, tests discovered/passed/failed/skipped, стабильные case IDs/assertion outcomes; crash/timeout/cancel/interrupted отдельно от FAIL и PASS |
| Диагностика | stdout/stderr, JUnit/TRX/Playwright JSON, trace/screenshots при применимости: refs, bytes, SHA-256, media type, доступность/redaction/gaps |
| Происхождение | controlled local executor identity/version или verified external project/pipeline/job identity; transport/call/event correlation, collectedAt, authenticity/integrity check. Agent report обозначать `AgentClaim`, не `ControlledExecution` |
| Актуальность | Исходный freshness key, вычисленное `Current/Stale/Unknown` и причины; outcome исполнения хранить отдельно и никогда не переписывать прошлый FAIL в PASS |

Freshness key минимально связывает:

```text
code SHA + фактическое содержимое inputs
requirements edition + approved acceptance plan
suite content + runner/operation profile
environment/config/data + application instance/build (для runtime)
```

Для первого выпуска любой новый существенный input даёт stale/unknown и повтор затронутых проверок. Семантическое решение «редакционная правка требований не влияет» позже может быть отдельной human/integrator impact assessment; LLM не должна молча переносить старый PASS. При новом commit SHA по умолчанию stale; reuse при идентичном content возможен только через отдельную host-проверенную equivalence-связь, не копирование результата с новым SHA.

Проверять свежесть **на запуске и непосредственно на переходе**, а не только по событию обновления. Проверка должна использовать snapshot/version fences: если требования/тесты/код поменялись между проверкой и commit перехода, результат отклоняется. Запускаемый snapshot нельзя параллельно редактировать; один HEAD при dirty checkout ничего не доказывает.

### Источник результата

- Local runner сам создаёт operation row до старта, выбирает закреплённые входы, запускает процесс и сам считывает реальный exit status и структурированный reporter output.
- PASS требует не только exitCode=0: тесты найдены, обязательные case IDs реально исполнены, нет неподтверждённых skips/нулевого набора, reporter и outputs соответствуют operation. Текст «PASS» в stdout не распознаётся как доказательство.
- Недоверенный reporter/test code тоже не становится истинным оракулом: смысл assertions сверяется с требованиями, suite отдельно проверяется и закрепляется. Исполнитель доказывает **что запущено и чем закончилось**, не полноту требований и не отсутствие всех дефектов.
- External CI adapter читает разрешённый проект/job по авторизованному API, сверяет SHA/config/job identity и скачивает результаты; присланная агентом ссылка или JSON — только кандидат. В MVP CI не обязателен.
- Stage JSON может ссылаться на evidence IDs и предлагать вывод. Trusted outcome, origin и timestamps нельзя задавать через `ProcessArtifactResult` или обычный stage-result.

## D4. Gate завершения

Не интерпретировать свободный `completionCriteria` как исполняемую политику. Добавить к выбранному snapshot простую декларацию обязательных check IDs/suite и applicability, отдельно от человекочитаемого текста.

Host проверяет:

1. Результат относится к текущему run/execution/continuation и разрешённому маршруту.
2. Реальное human approval на нужных редакциях осталось действительным, если оно требуется; тесты не заменяют принятие.
3. Все обязательные checks покрыты доверенными receipts нужного snapshot и suite, со свежей средой и допустимыми исходами.
4. Нет blocking failure, missing/unknown evidence, неразобранного skip или отсутствующего обязательного сценария.
5. QA/tool capability и suite provenance отвечают выбранному уровню независимости.

`decision.passed:true` — **предложение**, не допуск. При недостающем evidence host сохраняет причину отказа и блокирует переход без автоматического повторного запуска side effects. Integrator видит coverage/пробелы и предлагает конкретный возврат. Обход success-gate через другой success/finish/sequential путь также должен быть невозможен: проверяется доменная граница завершения для всех потребителей S07, а не один worker endpoint.

Обязательность gate и минимальные safety-правила не должны исчезать из-за model-authored процесса, выбора Light или refresh. Их изменение — отдельное авторизованное решение, не свободный Markdown-diff. Это не предложение сейчас изменить существующие права feedback-coordinator: перед введением защищённой policy нужно явно согласовать её владельца и порядок изменения.

«Неприменимо» не является PASS. Это отдельное обоснованное applicability-решение, связанное с requirements/scope/version; отсутствие тестов, доступа или запуска — blocker. Изменение applicability обязательной проверки требует разрешённого review/approval, не самовольного skip QA.

## D5. Повторы, сбои, хранение

- До внешнего старта сохранить operation ID, inputs, attempt и idempotency key `(run, execution, authorized request, check, fingerprint)`.
- Повтор доставки того же запроса возвращает существующий operation, не запускает процесс снова. Реальный rerun имеет новый attempt и ссылку на предыдущий, даже при том же fingerprint.
- Stop/retry/switch/refresh отзывают capability generation. Поздний receipt можно сохранить как исторический, но нельзя применить к новому execution автоматически.
- Crash между стартом процесса и сохранением результата: reconcile по подтверждённой identity процесса/операции; если доказательств нет — `Interrupted/Unknown`, никогда не success. Не обещать exactly-once внешнего кода; повтор только явный и безопасный для side effects.
- Result row + artifact/index/log записывать атомарно в SQLite. Для файлов: временный файл → hash → atomic rename → DB reference; незавершённый export — явный gap, а не PASS.
- Evidence/trace хранить вне build/publish outputs. Данные, действительно необходимые gate и воспроизводимости, должны сохраниться **до** удаления исходных sessions. S13 расширить известными evidence blobs, не разрешать чтение произвольных путей из model-output.
- HMAC/подпись на том же доступном агенту диске не заменяет изоляцию ключа. Локальный hash защищает целостность относительно доверенного manifest, не доказывает авторство против того, кто меняет и manifest.

# E. План малых изменений

Ниже последовательность **для согласования**, не начатая реализация. Каждая итерация — один проверяемый результат и отдельное человеческое принятие. Сначала пилот на новой задаче; действующие runs не конвертировать молча.

| Этап | Минимальный результат и критерий приёмки | Миграция / совместимость | Проверки | Откат |
| --- | --- | --- | --- | --- |
| E0. Spike trust boundary | На установленной V2 доказаны session deny-all/узкий writer/runner escape границы; зафиксированы допустимый threat model и способ запуска visible Chrome | Нет product migration; disposable проект/сессии, без изменений global skills/config | Запрет shell/edit-outside/MCP/subagent/control API, nested execute, config changes, reparse paths; проверка из исполняемого кода; отказ если ограничение не поддержано | Отозвать binding, убрать только свои fixtures/processes; выбрать альтернативу или остановить MVP |
| E1. Закреплённый QA-вход | QA-context builder выдаёт original request + approved requirements/plan + code/environment identity, без dev conclusions/reasoning; новый execution действительно отдельный | Additive contextPolicy в definition/snapshot; legacy absent означает прежний контекст; старые хеши читаются без переписывания | Golden payload; противоречащий dev PASS не попадает в trusted QA input; сохранение human answers/границ; continuation/restart не подмешивают старый input | Не выбирать новый профиль для новых задач; текущую opt-in остановить/сменить явно, историю сохранить |
| E2. Права обычных этапов | Один QA-профиль с deny-all и test-only capability; Developer не меняет protected suite; выявленный в E0 execution boundary реально применяется | Additive profile/version; snapshot identity учитывает новые поля только когда заданы; без смены прав живой сессии посреди turn | Operational negative tests всех escape-путей; stale session/generation denied; незнакомая версия политики Blocked | Отозвать capabilities; вернуться к legacy только явно с маркировкой reduced trust, не продолжать gated задачу как verified |
| E3. Suite baseline | Принятый план и исполняемые tests закреплены по содержимому; Developer/self-check не может заменить их; изменение expectations создаёт новую версию | Metadata/файлы рядом с existing artifacts; использовать текущий approval-механизм с точными версиями, включая pre-script согласование списка | Test edit против accepted suite отклоняется; candidate locator repair проходит review без смены ожиданий; stale plan/duplicate approval rejected | Сохранить версии; отменить pilot baseline, не выдавая старые проверки за принятие новой версии |
| E4. Контролируемый test receipt | Один check adapter (например Playwright) действительно запускает тест, сохраняет exit/cases/trace/hash и связывает code/suite/environment; модель не пишет outcome | Одна additive таблица verification operations + evidence kind/version; прежние Markdown остаются AgentClaim/legacy | PASS/FAIL/zero tests/skipped/reporter corruption/crash/cancel; поддельный LLM PASS не создаёт receipt; повтор запроса не создаёт второй запуск; restart reconcile | Отключить назначение новых операций, дождаться/остановить собственные; строки/артефакты не удалять; при schema rollback использовать совместимую версию/backup |
| E5. Freshness evaluator | Замена SHA, dirty inputs, suite, requirements, launch profile/config/instance делает результат непригодным; отсутствие данных даёт Unknown | Только новые typed evidence; не вычислять из старого Markdown вымышленные поля | Матрица каждого входа + неизменного rerender; гонка между оценкой и transition; changed code during run; no auto-copy при refresh | Вернуть evaluator предыдущей версии только для новых policy snapshots; не помечать stale как current ради обхода |
| E6. Evidence-gated transition | Один opt-in QA success-route не проходит без текущего доверенного receipt; integrator получает coverage и возвращает code/test/requirement issue отдельно | Additive gate metadata; legacy поведение сохраняется и явно обозначено; не менять пользовательское approval/publish | Forged PASS, чужой evidenceId, старый run/session, alternate finish/sequential bypass, changed suite, double-submit/late reply; existing approval regressions | Отключить создание новых gated runs; активную задачу остановить и принять отдельное решение о downgrade/refresh; исторический gate decision сохранить |
| E7. Сквозной пилот + архив | Реальная QA-сессия создаёт согласованный тест, обнаруживает намеренный дефект, не чинит app; Developer исправляет, QA повторяет; gate принимает только новый receipt; после archive доступны diagnostics | Новая версия шаблона только по явному выбору; расширить materials known blobs и schemaVersion | Visible maximized Google Chrome (`--start-maximized`, `viewport:null`), реальный HTTP/API; перезапуск observer/host на своей fixture; полнота evidence до cleanup | Сохранить pilot evidence, вернуть прежнюю definition новой revision; не переписывать запущенные snapshots |
| E8. Второй adapter и применимость | Один API/unit/integration check проходит тот же lifecycle; UI/API applicability задаются отдельно | Расширение checkType, не новая execution платформа | Успех сборки без runtime assertion не закрывает API case; negative/edge/data cleanup | Убрать adapter из новых профилей; старые receipts читать |

E0–E7 — минимальный надёжный пилот; E8 нужен для general-purpose покрытия, но не блокирует демонстрацию одного UI сценария. Не объединять E2/E4/E6 в большой «framework patch».

## E1. Общая стратегия совместимости и отката

- Additive nullable metadata; отсутствие новых полей сохраняет старую семантику/исторические hash shapes. Нельзя изменением сериализатора сделать все старые snapshots невалидными.
- Для новых enforceable задач обязательный policy version/gate; default отсутствующего evidence — Unknown, не grandfathered PASS.
- Run snapshot остаётся авторитетом; новые шаблоны/профили не меняют активный run без явного действия. Refresh создаёт новые IDs с provenance, но **не переносит автоматически свежесть** evidence на другой код/suite/policy.
- Семантику approval не расширять от «актуальные документы приняты» до «разрешены любые команды». Публикация Git/GitLab по прежним отдельным разрешениям; Integrator не получает скрытое право push/merge.
- Миграции проверять на копии БД: legacy no-timing/no-criteria/no-profile, active waiting/blocked/running/stopped, refresh/switch/history, roll-forward новой revision. Бэкап до schema change; бинарный downgrade допускается только после проверки чтения новой enum/schema, иначе откат через backup с отдельным решением о потере новых данных.
- Флаги rollout не должны превращаться в тихий обход обязательных checks. Отключение executor приводит к Blocked/Unknown, не к принятию prose.
- Все repository build/smoke запускаются через `scripts/invoke-verify.ps1` с уникальным стабильным SessionId; одна цепочка под одной блокировкой. У runtime-пилота — отдельная БД/порты и cleanup только своих ресурсов.

## E2. P1: необязательный Spike без новой подсистемы

Использовать существующий Supporting artifact или раздел исследовательского документа; отдельный `Spike.md` только если эксперимент достаточно самостоятельный. Перед окончательным согласованием решения разрешён переход на короткий experiment stage и обратно. Не создавать обязательный stage каждой задачи.

Контракт результата:

1. Вопрос/гипотеза и критерий различения исходов.
2. Почему нужна проверка и какова цена неверного предположения.
3. Входы/среда/версии и ограничения эксперимента.
4. Фактически выполненные действия и наблюдения, отдельно от интерпретации.
5. Evidence IDs/логи/репродуцируемая команда.
6. `Confirmed/Refuted/Inconclusive` с границами обобщения.
7. Конкретное влияние на requirements/decision/plan и требуемое пересогласование.

Scope/time/cost budget эксперимента согласуются, если он запускает сервисы, использует внешние данные или меняет среду. Prototype code хранится отдельно от production patch; перенос не обязателен. Для исследования до task worktree не нарушать текущий запрет на product edits: read-only probe или отдельно разрешённый disposable каталог/стенд. Успех одного наблюдения в заданных условиях не становится универсальным фактом о стороннем API.

## E3. P1: три режима в одном процессе

Сначала общий risk assessment; сохранившийся mode/reason — часть snapshot. Не менять существующие human gates без явного решения. Не делать три копии 37-stage JSON.

| Режим | Подходит | Минимальная глубина |
| --- | --- | --- |
| Light | Локальная обратимая правка, малый diff/число компонентов, известное решение, нет влияния на безопасность/данные/интеграцию | Краткие критерии в существующих requirements, Developer/self-check, применимые controlled checks и evidence; независимый QA хотя бы для затронутого поведения. Без отдельных layer critique/approval циклов только после явного принятия этой политики. Без GitLab при локальной задаче, но не в обход обязательной интеграции проекта |
| Standard | Обычная разработка с несколькими сценариями/компонентами | Принятые требования/план, QA-preparation/execution, review, обычная integration; адресные rework и обязательные evidence-gates |
| Strict | Данные/миграции, auth/security, плохо обратимое изменение, сложный каскад/интеграция, большая неопределённость или тяжёлые последствия | Spike по существенным неизвестным; дополнительные независимые проверки/negative cases, более сильная execution boundary, явное человеческое принятие критичных решений и остаточных рисков |

Выбор не по одному размеру diff. Оценивать масштаб, неопределённость, безопасность/данные, обратимость, интеграцию и последствия; высокий риск по одному фактору может требовать Strict. Неизвестный риск не означает Light. Рекомендацию даёт агент, существенное снижение режима подтверждает человек. Эскалация при обнаружении новых факторов фиксируется в истории.

Реализовать сначала простым risk-mode + несколькими условными маршрутами общего определения, не language для генерации workflow. Неприменимость слоя/теста должна быть проверяемой, а не «агент выбрал короткий путь». Во всех режимах неизменны permissions, публикационные запреты, секреты, обязательные technical checks и запрет stale evidence.

**Накладные расходы сейчас:** исходные approvals, пять возможных layer approval/commit тройк, отдельные ui-test/verify, human artifact review, GitLab review/reply, повторные tests, integration и retrospective. Это структура, не измеренная стоимость. Сначала измерить число реально исполненных этапов, user touches и повторов; не убирать recheck, появившийся из реального defect, только ради красивого shorter graph.

## E4. P1: provenance и качество review

### Связи без knowledge graph

Переиспользовать task/run/execution/artifact/comment IDs, `SourceArtifactId`, process version origin и log sequence. Добавить ограниченный набор typed refs в metadata:

```text
requirement R-1 → initial request / user decision / requirements edition
decision D-1 → research claim / spike / code location
acceptance case A-1 → requirement R-1@edition
verification receipt → A-1 + suite hash + code snapshot
finding F-1 → code range@SHA + reproduction receipt
resolution → F-1 + fix SHA + regression receipt
acceptance → exact requirements + suite + evidence set + residual risks
```

Стабильные R/A/D labels могут жить внутри существующих документов; references обязательно содержат редакцию, не только имя файла/номер строки. Для refresh сохранять исходные IDs/provenance и явно сопоставлять новые, не терять links при копировании.

Каждое важное утверждение различает `VerifiedFact`, `Observation(conditions)`, `Inference(sources)`, `Assumption`, `Unverified`. Автор, source и confidence не заменяют проверки. Подтверждённое наблюдение API в одной версии/окружении нельзя автоматически обобщать. Dependency links позволяют пометить зависимый вывод на пересмотр после изменения источника; сначала достаточно явной локальной маркировки stale, без глобального truth engine.

### Finding и его судьба — разные записи

Расширить existing comment metadata либо linked Supporting finding, не заводить параллельный трекер:

- problem, repository/file/symbol/range **@commit SHA**;
- expected/observed behavior и условия/шаги воспроизведения;
- impact и severity;
- `ConfirmedDefect / ProbableDefect / Risk / Improvement / Style`;
- evidence refs и известные ограничения;
- proposed action, author/session, requirement refs.

Severity — последствия, kind/confidence — степень установленности; «Critical risk» не равен «подтверждённый Critical defect».

Существующие Planned/Addressed/Rejected/NeedsClarification сохранить как workflow resolution. Отдельно фиксировать adjudication: `Confirmed/Rejected/Obsolete` с решением человека/интегратора и rationale; «Addressed» требует fix и regression evidence. Агентская оценка причины остаётся гипотезой, пока не подтверждена. ReviewResolution не должен сам давать approval.

Метрики: подтверждённость, полезность/время до исправления, причины отклонения, дефекты, пропущенные review. Не рейтинг по числу замечаний; отсутствие замечаний не доказывает ни отличное, ни плохое review без дальнейших данных.

## E5. P2: метрики и сравнение версий

Начать read-only отчётом поверх S12/S15, не dashboards/warehouse. Для каждого числа — определение, единица, coverage, unknowns и источник.

| Метрика | Что можно сейчас | Что добавить / оговорка |
| --- | --- | --- |
| Lead time постановка → принятие | Run history/timing/CompletedAt дают часть границ | У ProjectTask нет отдельного надёжного CreatedAt, у log нет timestamp. Completion процесса после интеграции/ретроспективы не равно первому human acceptance. Добавить timestamps этих событий на будущее; историю не выдумывать |
| Processing и ожидание человека | Уже есть раздельные stage counters | Не называть processing временем активного reasoning/CPU; outages/tool waits могут быть внутри. Refresh queue Waiting тоже не human wait; учитывать отдельно. Параллельные sessions суммировать как effort, не wall-clock |
| Возвраты/повторы | execution numbers, выбранные маршруты/логи | Разделить rework, format recovery, connection retry, human clarification и плановую проверку |
| PASS rate | Текстовые отчёты есть | После E4: per-check verified attempts; не считать неисполненный skip успехом; приводить denominator |
| Flaky | Сырые историю/tools можно изучить | Только разные outcomes одного case на одинаковом code/suite/environment; изменение среды или кода — не flaky; сохранять все attempts, не только последний зелёный |
| Confirmed/false findings | Есть ответы на comments | Нужен adjudication, иначе это self-reported resolution rate. Obsolete считать отдельно от false positive |
| Ручные вмешательства | user comments, native question/permission replies, lifecycle actions | Различать обязательное принятие решения и аварийное спасение; отправленное уведомление не действие человека |
| Стоимость | Native usage и model/variant доступны через материалы | Только фактическая usage с источником и проверенной ценой/тарифом/датой. Нулевые catalog costs/подписочная quota не доказывают нулевую цену. Денежная стоимость — null при отсутствии достоверных данных |
| Defects после принятия | Нет специальной связи | Explicit defect→task/acceptance/check link; не выводить из похожих текстов/номеров без подтверждения |

Сравнивать версии по definition fingerprint фактических snapshots, а не по текущему названию процесса. Старый snapshot без каталожного revision всё равно воспроизводим по содержимому, но нельзя угадывать revision, если соответствие неоднозначно. Дополнительно фиксировать skill/toolchain/policy версии; один process version не покрывает изменившиеся глобальные инструкции.

Сопоставимые cohorts: проект, тип задачи, риск/масштаб/неопределённость, число затронутых слоёв, runtime и MR cascade, модель/reasoning и доступность среды. Считать медиану/разброс и объём выборки, показывать незавершённые задачи, не выбирать только successful runs. До/после без контроля смены модели и сложности — корреляция. Малый пилот даёт наблюдения, не доказанный причинный эффект процесса.

## E6. P2: проверяемая эволюция процесса/skills

S16–S17 уже позволяют получать incidents, сопоставлять feedback и менять определение отдельными сессиями. Развивать этот контур:

1. По материалам нескольких задач выделять повторяющийся pattern с точными task/stage/evidence refs. «Одна модель сказала часто» недостаточно.
2. Рядом с draft-change сохранять причину, ожидаемый эффект, затронутые правила и regression fixture. Не заполнять reusable инструкции историей инцидентов.
3. Перед apply выполнять применимые deterministic fixtures: codec/domain/gate/snapshot compatibility; для launch/Playwright — отдельный operational replay в разрешённой среде. LLM replay сам по себе не доказывает улучшение.
4. Coordinator рассматривает actual draft + receipts + остаточные риски. Текущее право auto-apply определений не менять скрыто; предложение обязательного replay/дополнительного human gate — отдельное согласование. Изменение целей, approvals или полномочий требует человека независимо от зелёных fixtures.
5. Публиковать новую revision, не менять текущие runs; затем наблюдать сопоставимые задачи и rollback/regression rate.
6. Для global skills/instructions — только предложенный diff, replay и отдельное пользовательское разрешение; не автоприменение. Skills версионировать/хешировать там, где это реально возможно; unknown не заменять текущей версией.

# F. Что не следует реализовывать

1. **Новый orchestrator/scheduler/DAG ради QA.** Уже есть независимые stage sessions и последовательные маршруты.
2. **Новый approval engine.** Существующий exact-version gate ценен; его нужно переиспользовать и дополнить evidence, а не заменить LLM-интегратором.
3. **Новый процесс запуска приложения.** Профили, task ownership, ports/jobs и safe stop уже реализованы. Нужны build/instance/readiness receipts и граница полномочий, не ещё один launcher.
4. **Отдельный evidence microservice/event bus/object storage/graph DB.** Сначала одна таблица операций, typed artifacts и известные local blobs.
5. **Универсальный sandbox для всех проектов до пилота.** Сначала доказать конкретную минимальную границу. При её отсутствии честно блокировать enforceable mode, а не заменять sandbox промптом.
6. **Считать хеши архивов, stage snapshot или `Processed` доказательством тестового PASS.** Они подтверждают другие свойства.
7. **Принудительный Spike, все слои и все документы для каждой задачи.** Включать по неопределённости/риску; расширять existing artifacts вместо document bureaucracy.
8. **Три почти одинаковых больших process definitions.** Один общий граф/политика и явные режимы, без изменения active snapshots.
9. **Смена модели как доказательство независимости QA.** Другой provider/model может быть дополнительным diversity, но не заменяет контекст/права/контролируемое исполнение.
10. **Полная автоматическая семантическая актуализация знаний.** Начать с edition/fingerprint/typed refs; «LLM считает правку несущественной» не сохраняет PASS автоматически.
11. **Новый review tracker/координатор самоулучшения.** Существующие comment IDs, ReviewResolution, feedback drafts и coordinator уже покрывают большую часть lifecycle.
12. **Автоматическое изменение global skills, approval/publish прав, массовый refresh активных задач.** Только отдельное решение; старую историю не сертифицировать задним числом.
13. **Стоимость из каталожных нулей, эффективность из числа замечаний, причинность из корреляции.** Показывать unknown и ограничения данных.

## Проверка этого аудита

Код приложения, шаблон процесса, пользовательская БД, конфигурация OpenCode и глобальные skills не изменялись. Содержательные изменения ограничены этим отчётом и исследовательской записью `.agent-work/tasks/ai-dev-live-audit/`; проверки также создали обычные build outputs и изолированные fixture-артефакты.

Изолированные проверки существующих механизмов выполнены одной цепочкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId audit-aidevlive-6f28 -Command 'dotnet run --project tests/ITR101StageCriteriaSmoke; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/SessionModuleSmoke }'
```

**Результат: exit code 0, обе проверки PASS.** Блокировка получена и освобождена штатно, длительного ожидания чужой сборки не было.

- `ITR101StageCriteriaSmoke`: операции критериев, неизменность task snapshots, изменение/проверка хешей, дедупликация, backward links и семь исторических форматов.
- `SessionModuleSmoke` без `--live`: HTTP/SQLite create/read/messages, deny-all публичного create, parent/ID ownership, legacy transport, pagination через контролируемый HTTP fixture, concurrency, restart и сосуществование историй миграций. **Реальный shared OpenCode не вызывался**, модель не запускалась.
- Fixture-артефакты: `artifacts/session-module/4d8f2f1898a34d78b62024c94ed56fe3/`.

Это проверки существующих snapshot/session механизмов, **не** проверка предложенного MVP, независимости реальной QA-модели или реального Playwright-приёмочного прогона. Полная сборка/test suite, browser, live permissions, runtime приложения пользователя и CI/GitLab здесь не проверялись.

Прочитаны также существующие smoke-сценарии `ITR103WorkflowSmoke`, `ITR120IndependentRunsSmoke`, `ITR140UiTestStageSmoke`, `UiScenarioRepositorySmoke`. Часть из них проверяет структуру правил/маршруты с контролируемым transport, а не работу реального QA. В этом аудите они не запускались; наличие в дереве не объявляется PASS.

## Решение, предлагаемое для следующего шага

Согласовать **только E0: короткий Spike границы полномочий и trusted execution**, с disposable fixtures и конкретной матрицей отказов. По его фактам выбрать минимальный enforceable вариант и уточнить E1–E7. Не начинать большой рефакторинг и не ослаблять существующий процесс ради демонстрационного зелёного результата.

### Дополнение после разрешённого E0

Spike выполнен: [наблюдения, матрица и следующий выбор](todograph-stage-authority-spike.md). Native tool denials подтверждены, но exact allowlisted shell-команда и Job-owned процесс смогли изменить synthetic acceptance вне worktree. Это опровергает достаточность tool permissions/Job для защиты от исполняемого проектного кода. Нужен отдельный выбор execution boundary; E1–E7 ещё не реализованы.

В актуализированной рабочей копии также исследованы `Feedback/Recovery/TrustedRepairProfiles`, `RepairFileTools`, `RepairVerifier`, `OpenCodeRepairAgent`: уже есть alias-only file capability, pinned checker SHA и host-owned проверка ремонта. Это уточняет частичное покрытие controlled verification: оно существует **для ограниченного ремонта**, не для ordinary QA/completion gates. Нет основания дублировать этот механизм или считать, что он сам обеспечивает OS sandbox. Источник: `src/TodoGraph.Api/Feedback/Recovery/`; проведён `RepairProfileSmoke` без live-модели.
