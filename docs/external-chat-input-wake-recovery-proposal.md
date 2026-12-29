# Проект: одна дополнительная доставка после исчерпанного NotSent retry

Статус: **предложение, не реализовано, не установлено, не разрешает доставку**.
Основание — адресный ответ **«Подготовить проект»**, только проектирование.
Итерация ITR-WAKE-RECOVERY-001; исходная база `4aa6c4e`.

## Результат и граница решения

Предлагается отдельная операторская операция SessionManagement для **одной**
дополнительной попытки доставки того же ожидающего уведомления, когда original
и единственный прежний child достоверно завершились NotSent.
Это реальное расширение политики количества попыток, **не** устранение ошибки
ChildAlreadyExists и **не** переименование запрещённого второго retry.
До отдельного принятия нового контракта действующий запрет сохраняется.

Главный риск — принять отсутствие ответа за отсутствие отправки и повторить
возможный native эффект. Главное проверяемое свойство проекта: никакой
Submitting/Accepted/Unknown/неполный или повреждённый lineage не допускает операцию.
При успешной доставке сохраняется исходное уведомление; новая команда не создаётся.
Доставка не разрешает исполнителю повторять прерванную shell-команду.

Разрешены сейчас только анализ и этот документ. Реализация, миграция, установка,
реальный POST/PATCH, новый child, изменение №22/dispatcher/permissions не выполнены.

## Проверенное исходное состояние

[Исправление совместимости 2.6.7](opencode-267-compatibility.md) установлено:
WorkTurn Complete=true, queued-inputs HTTP200. На 29Dec2026 UTC owner подтвердил:

| Объект | Подтверждение |
| --- | --- |
| Проект / ссылка | `58fdc758-a4ff-41f7-b9c0-dae4ed019fc1` / `3e881ab4-47b2-49e0-8fd8-277bd455efd0` |
| Сессия / ввод | `ses_d77888c6fffel8fdIUBcemtrPp` / `msg_2a802f408002JSL6nQlojiK5t0` |
| Ввод | Один synthetic, delivery=steer; это уведомление об отмене shell, не сообщение человека |
| Revision | `B80C20A2E5EE11123ECB5A00EE2050D7B659DD8968CB1196EF3C546A8CB4C879` |
| Original | NotSent / PreSubmitUnconfirmed, время `2026-12-24T18:39:53.4327428Z` |
| Единственный child | NotSent / ObservationExpired, время `2026-12-24T22:12:06.4888028Z` |
| Старый retry-check | Ready=false / ChildAlreadyExists |

Это историческое подтверждение, не текущий допуск новой операции. Состав шагов
нового preflight должен читать **сам owner**; detached receipt не заменяет свежую
полную проверку lineage. Статус №22 active/pool-2 и её прежний владелец сохранены.

## Владелец и рассмотренные варианты

1. **Оставить прежнюю политику.** Без изменений и новой доставки; №22 продолжает
   ожидать решения. Допустимый отказ от предложения.
2. **Добавить отдельный адресный recovery-контракт владельца — предлагается.**
   SessionManagement владеет native transport, durable receipts, command gate,
   snapshot/identity и обязательными fences. DevelopmentChat — только существующий
   caller-bound SDK/HTTP bridge, без собственной БД, native SDK и фонового worker.
3. **Снять ChildAlreadyExists / перезаписать child / новый input или alias /
   ручные native PATCH / restart для пробуждения.** Отклонено: теряется история,
   обходится лимит либо возможно повторное исполнение. Общий бесконечный retry
   framework также не входит в предложение.

Отдельный плагин-владелец дублировал бы SessionManagement и не мог бы надёжно
защитить остальные send/adoption пути. Нужен минимальный additive SDK/host contract,
не проектная ветка по номеру №22. Конкретные ID выше — данные проверки, не hardcode.
Библиотеки остаются прежними: EF/SQLite, System.Text.Json, существующие limiters.

## Предлагаемый публичный контракт

Все имена ниже **проектные**; сейчас этих методов/маршрутов/capability нет.
Область — существующие consumer/project/link/originalInputId:

| Операция | Проектный HTTP относительно `.../queued-inputs/{inputId}/wake` | Смысл |
| --- | --- | --- |
| `CheckInputWakeRecoveryAsync` | GET `/recovery-check` | Ограниченный свежий preflight, без записи/доставки |
| `RecoverInputWakeAsync` | POST `/recovery` | Одна отдельно разрешённая новая попытка |
| `InputWakeRecoveryAsync` | GET `/recovery` | Pure original recovery receipt, без native I/O и изменений |

Проектный marker: `external-chat-input-wake-recovery-v1`.
Старый host/provider: explicit NotSupported, не native fallback.
SDK расширяется additive DIM; прежние методы/форматы original и retry не меняются.
Доступ и consumer identity связывает существующий isolated host bridge; caller
не задаёт native URL/session/directory/Ready и не подменяет ownership/disabled.

Минимальный POST body — три обязательных поля:

- `expectedLineage`: owner fingerprint всей неизменной original+steps+child+steps
  и подтверждённого адреса. Один closure digest вместо дублирования нескольких
  ожидаемых объектов; учитываются состояния, codes, времена и fingerprints.
- `expectedRevision`: точная revision свежего полного input snapshot.
- `approvalReference`: ссылка на **новое адресное** человеческое решение о
  дополнительной доставке именно этого input, не согласие на проектирование.

Первые два значения — по64 hex chars, approval —1–1024 chars без control chars;
strict body <=2КиБ, duplicate/unknown fields отклоняются. ApprovalReference —
audit, **не аутентификация и не доказательство согласия**. Действуют прежние
host permissions; исполнитель обязан предъявить настоящее адресное согласие.
Ready=true и наличие capability не дают его автоматически.

Check возвращает `ready/code/expectedLineage/expectedRevision/observedAt/contract`;
не экспортирует raw steps, input payload или provider metadata.
Receipt содержит scope, lineage/revision, state/code/observedAt/contract.
Original и child читаются прежними GET: не нужна вложенная копия всей Domain-модели.
До согласования не требуется новый экран: это намеренно операторский backend/API
этап. Он не объявляется готовой пользовательской UI-фичей.

## Допуск и атомарная регистрация намерения

Под прежними command limiter и SessionCommandGate owner заново проверяет:

1. Существующий link, direct role, consumer/project/worktree availability и
   неизменные native session/directory; никаких alias-переадресаций.
2. Валидность original и его <=2 steps, валидность единственного child и его <=2
   steps; **оба** outcomes NotSent и **каждый** имеющийся step NotSent.
   Нулевой набор steps допустим только при валидном NotSent parent.
   Отсутствующий original/child, лишние/orphan/corrupt steps — отказ, не NotSent.
3. Неизменные связь child→original, lineage digest, historical revision, отсутствие
   другой recovery для тех же native SessionId/InputId независимо от alias.
4. Общие send/continuation/adoption fences, отсутствие возможной прежней отправки,
   idle project workflow. Состояние очереди задач проверяет её владелец через свой
   публичный API: эта операция не меняет Status/Agent и не обходит workspace Unknown.
5. Свежий стабильный before/after identity+boundary+полный input snapshot:
   Idle/succeeded/stop, нет questions/permissions, ровно один user/synthetic,
   тот же input/payload/revision; compaction/move/multiple/changed — отказ.

Read-only check не пишет intent и не резервирует исполнение. POST повторяет guards
после ожидания слота. Лишь успешный admission записывает новый recovery intent,
привязанный к точному lineage, в одной транзакции с уникальным native-pair ключом.
SQLite uniqueness плюс общий gate защищают от конкурентного/alias вызова.
Не вводить caller-selected attempt UUID: один recovery address на исходный input.

Новая таблица `external_input_wake_recoveries` и отдельная таблица её steps —
предложение для миграции, не существующая реализация.
Прежние четыре таблицы original/child/steps **не переписываются**. Один recovery
на пару SessionId/InputId; новый approval/revision/request/alias не создаёт ещё один.
После его NotSent также нет автоматической следующей попытки.

## Выполнение и неопределённость

Используется прежний bounded двухфазный pipeline, не новый native механизм:

| Исходная delivery | Разрешённые эффекты только после нового согласия |
| --- | --- |
| queue | Один PATCH того же input в steer |
| steer | PATCH в queue, повторная полная проверка ожидаемого queued snapshot, PATCH в steer |

Перед **каждым** PATCH durable step сохраняется как Submitting; успешный native204
фиксируется как Accepted. До возможного эффекта подтверждённый отказ — NotSent.
После возможного эффекта/потери ответа — Unknown, не NotSent. Принятый queue и
неподтверждённый steer сохраняются раздельно; автоматического «доделывания» нет.
Это не атомарная операция и не native CAS относительно других клиентов.
Исходное пятисекундное окно свежести не увеличивается. Медленное чтение может
снова дать ObservationExpired; предложение не обещает, что №22 непременно запустится.

Состояния: Recorded → Rearming/Queued/Submitting → Accepted либо NotSent/Unknown.
Recorded/Submitting после аварии остаются fenced; отсутствие процесса/receipt/input
не даёт доказательства отсутствия эффекта. Автоматический restart recovery не входит.
Отмена до регистрации не создаёт намерения; после возможного эффекта — только
исходный status, не rollback/новый POST. Cancel/defer не удаляют ввод или историю.
Accepted означает приём доставки, не выполнение №22.

При потере ответа клиент читает **только GET той же recovery**. Даже Missing —
не разрешение повторного POST. Одинаковый POST уже существующего intent может
вернуть только его receipt; изменённый payload — conflict, никогда новый PATCH.

## Общие fences и ресурсные границы

Не добавлять отдельный семафор на запрос. Сохранить общий FIFO:
command1active/16queued, read2active/16queued,25с deadline и SessionCommandGate;
generation/task tracking, cancellation/drain и освобождение ресурсов — прежние.
Read-only области и чужие GET остаются независимыми; полный payload не логируется.

Обязательно расширить **общий** `DemandContinuationFenceCore` recovery+steps closure:
Recorded/Rearming/Queued/Submitting/Unknown/corrupt/missing-parent/overbudget
блокируют новые sends/continuations/adoption во всех прежних callers.
Проверять bounded64records/128steps с overflow witness, не скрывать хвост SQL-фильтром.
Только валидные terminal Accepted/NotSent снимают этот fence; старые fences сохраняются.
При исполнении уже зарегистрированного recovery нельзя обойти свой fence общим
`ignoreRecovery=true`: допускается только точный собственный durable intent под gate,
без исключения остальных возможных операций.

Точечные места будущей реализации:

- `ExternalChatSessions.InputWakeRetry.cs`: lineage validator, без изменения старого
  ChildAlreadyExists или переоткрытия прежнего child.
- `ExternalChatSessions.QueuedInputs.cs`: переиспользуемые snapshot/delivery проверки.
  Нынешние `row is StoredExternalInputWakeRetry ? retryStep : originalStep` и
  `WakeFingerprint` нельзя применять к новой entity через default original:
  нужен исчерпывающий typed выбор трёх journal/step families, unknown family — отказ.
- `ExternalChatSessions.Continuations.cs`: общий recovery fence; прежние direct и
  coordinator/adoption callers получают его через уже существующий единый метод.
- Persistence/model/migration: две новые owner-таблицы, constraints, no rewrites.
- `ModuleContracts.Sessions`, isolated bridge/generated JSON и DevelopmentChat
  endpoints: только три новые операции, строгие DTO, caller binding и old-host отказ.
- Инструкции затронутых операторских агентов: installed capability != consent,
  original IDs/GET-on-Unknown/никакого второго legacy retry; проверить фактическую
  initial/continue/recovery передачу до использования. Dispatcher не автозапускает recovery.

## Проверки и отдельные решения перед реальной доставкой

Это **план проверок**, они ещё не реализованы/не запускались для нового контракта.

| Сценарий | Критерий |
| --- | --- |
| Original+child NotSent,0steps / valid NotSent steps | Только явно согласованная единственная recovery |
| Каждая Submitted/Unknown/Accepted/Queued/corrupt/лишняя/orphan ветвь lineage | Отказ до intent/PATCH |
| Changed original/child/identity/input/revision, alias/foreign/disabled, expired snapshot | Отказ, исходные данные сохранены |
| Параллельные POST и разные aliases/approval | Один intent, максимум один pipeline |
| Противоположные delivery, между шагами вопрос/изменение/таймаут | Отдельные step receipts, без второго эффекта при отказе |
| Потеря ответа до/после каждого commit/PATCH, restart с populated legacy DB | Pure original GET, нет повторной доставки/переписывания истории |
| Новый recovery через старую step factory/fingerprint | Явный отказ, нет записи в original/child steps |
| Unknown recovery → direct send/G1/adoption через все callers | Общий fence, включая tail/overflow/corrupt records |
| Shared mixed API limits, cancellation/shutdown,6isolated collections | Прежний общий budget и actual I/O drain |
| Old host/consumer, public/227/267 profiles, старые queued/G1 suites | Explicit NotSupported или прежнее поведение, без fallback |
| Accepted delivery | Отдельная read-only проверка фактического owner progress; не done по receipt |

Перед применением нужны **разные адресные решения**:

1. Принять политику одной дополнительной попытки и разрешить реализацию описанного
   owner/SDK/bridge среза и private-проверок — без реальной доставки.
2. Согласовать точный проверенный host/DevelopmentChat release, штатно установить
   и подтвердить installed capability/read-only preflight на исходной ссылке.
3. Отдельно согласовать **новую доставку** точного input №22 после свежих owner/
   queue/operation guards. Сохранить scope/expectedLineage/revision до единственного POST.
   Исторические значения из этой страницы не использовать как свежий admission.
4. После Accepted читать прежнюю сессию/фактический progress; статус и интеграцию
   задачи ведёт её исходный владелец. Не выдавать пробуждение за выполнение задачи.

Согласие на этот документ не заменяет ни одного из этих решений.
