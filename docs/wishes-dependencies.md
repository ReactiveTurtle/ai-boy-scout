# Ожидание зависимостей очереди — №13

## Адресная отметка неполной legacy-истории — ITR-Q4

Владелец — существующая project queue CLI, не read-only UI/плагин и не новый
реестр. `status.capabilities.historyCheckpoint=wish-history-checkpoint-v1` сообщает
поддержку операции, **не согласие и не готовность исполнения**. `list`/`status`
показывают `historyContinuity`: Complete, MissingPrefix, AcknowledgedIncomplete или
Invalid, свежую revision и исходную отметку. Неполная история никогда не называется
полной. Само чтение ничего не меняет; отказ не разрешает обычный resume как обход.

Только после нового адресного решения человека допустим `checkpoint-history`:

```powershell
$row = & $cli list -Id $id
# Сначала проверить capability, исходные identity и реальное согласие.
# originalRequest сохраняется один раз ДО команды; не новый GUID при потере ответа.
& $cli checkpoint-history -Id $row.Id -Session $row.Session `
  -RequestId $originalRequest -ExpectedBlock $row.Block.id `
  -ExpectedHistoryCount $row.History.Count -ExpectedRevision $row.HistoryContinuity.revision `
  -AcceptIncompleteHistory -ApprovalReference '<адресное решение>' `
  -Reason '<почему явно принимается отсутствие начала истории>' -Json
```

RequestId —32lowerhex, revision —64lowerhex; ApprovalReference≤512, Reason≤2000,
непустые. Они audit в прежней same-user CLI boundary, не аутентификация/Ready.
Операция под registry.lock требует исходные session/worktree/actual branch,
blocked/wish-dependency с одним integer edge, отсутствие question return/correction,
свежие Block/historyCount/полную raw record revision. Original operation/lease/
OwnerResolution и ResumeDelivery guards сохраняются. Missing/invalid evidence — отказ.
Native HTTP/read/POST здесь нет: отметка не допускает сессию/слот и не удаляет ребро.

Разрешён только отсутствующий **префикс** при непустой, типизированной и непрерывной
сохранившейся цепочке с корректными временем и текущим tail. Нет автоматического
исправления внутренних разрывов, дат, чужого владельца, неполных событий или истории
Complete. Prefix ограничен4096событиями/1MiB serialized JSON. История не дополняется
выдуманными new/claim: сохраняются исходные события и их semantic fingerprint,
отдельный immutable `HistoryCheckpoint` с `prefixComplete=false` и ровно одна новая
blocked→blocked audit запись. Block, original receipts/resolutions/delivery неизменны.
Checkpoint не доказывает отсутствовавшую историю и не разрешает повтор Unknown.

Q1 и Q2 проверяют checkpoint identity, fingerprint всего исходного префикса, точную
audit запись и непрерывность всей последующей цепочки. Изменённый префикс/checkpoint
или новый разрыв — Invalid/отказ. Обычная полная история проходит прежним путём.
После потери ответа сначала `list` по исходному Id/RequestId; exact replay возвращает
исходную отметку без записи только пока остальные guards это допускают. Другой
payload/RequestId не заменяет checkpoint. Проверка не считается новой попыткой.

Следующая Q1-регистрация — отдельное уже подтверждённое адресное решение с новым
свежим HistoryCount; отметка сама не создаёт intent/доставку. Существующий Q3 читает
текущую CLI для каждого прохода/child, поэтому изменения owner scripts не требуют
перезапуска dispatcher/OpenCode/host или установки другого плагина.

Сохраняемые частные проверки: `tests/wishes-history-checkpoint-smoke.ps1`,
`tests/wishes-correction-lifecycle-smoke.ps1 -Output <fresh> -LegacyHistoryCheckpoint`
и прежние Q1/Q2/Q3/legacy regressions, только под invoke-verify/своим SessionId.
Реальное применение требует адресного решения и операционной проверки, не только source.

Поставка/проверка23Dec2026: owner source `122cc0a` интегрирован локально после
107адресных проверок и15regression suites. По отдельному решению checkpoint применён
к №16: исходные3события и Unknown receipts сохранены, затем существующий dispatcher
однократно доставил continuation; реальный owner `lock-state` подтвердил HandedOff.
Подробности и ограничения — [операционная запись](wishes-history-checkpoint-release-2026-12-23.md).

## Q3 source: bounded fair dispatcher для зарегистрированных correction intents

Исходный владелец — единственный project dispatcher `wish-pool.ps1`, singleton
`pool.lock` сохраняется. Read-only плагин не владеет admission. Это source/private
срез, не разрешение на реальную установку, Start или регистрацию intent: требуется
реальное адресное поручение с областью и отдельные применимые compatibility/operational
gates. Разрешение конкретной сессии не становится глобальным grant в этом документе.

На проход выбирается **один candidate и одна логическая canonical Q2 phase**.
Requested(blocked)/PublicationInterrupted → prepare-correction; Prepared/Sending/
Unknown/RollbackInterrupted → correction-delivery. Sending/Unknown означает только
original receipt GET у Q2 owner, не retry POST. Prepare link+facts и delivery facts+POST
не разделяются 30-секундным tick: целая bounded phase исполняется одним последовательным
`pwsh` child с ArgumentList и original Id/Session/CorrectionId/HistoryCount/revision,
заново прочитанными из публичного owner list. Pool не создаёт intents и не решает obsolete
edge, не принимает Ready/LLM/native testimony, не вызывает HTTP/provider для коррекций.

Fairness — ordinal key (numeric Id padded + original correction GUID), round robin по
всем текущим eligible phases, включая Unknown. Cursor в existing `pool.status` сохраняется
после выбора даже при отказе/CAS mismatch; при рестарте читается с проверкой GUID/формата,
при отсутствии/повреждении начинается deterministic первый круг. Никаких исключений по
конкретным номерам задач, active-first starvation или дополнительных фоновых workers.
3active/9issued/session/operation/receipt/slot/strictIdle/CAS остаются у canonical Q2 owner.

Любая pending correction защищена до legacy WatchWish/ReconcileWishDelivery/
ResumeDependencyWish/SendPreparedWish, даже если не выбрана в этом проходе. Fresh owner
record перечитывается перед входом в legacy путь. Sent не расходует candidate budget
повторным GET каждый tick и не становится wait/nudge по native Running/Idle/тексту:
ждёт настоящего owner transition/new owned lifecycle. ClosedNotSent/local-no-submit
не превращаются в ordinary dependency resume или новую попытку. Requested waiting с
WaitReturnState ждёт человека; forms/permissions не отвечаются. Invalid/non-null
inconsistent data — явная диагностика/fail-closed. Q1 Closed и HandedOff не являются
вечным fence для обычной работы. Остальной legacy native flow не мигрируется этим срезом.

### Child lifecycle / heartbeat / Stop / продолжение

Pool держит singleton lease на всю original CLI phase, последовательно дренирует оба
redirected streams (capture каждого ≤65536chars, переполнение не мешает drain), публикует
heartbeat примерно раз в секунду и ждёт **исходный child terminal**. Нет kill/timeout→
NotSent/нового GUID/повторной phase из ошибки stdout. Ошибка/отсутствие результата —
диагностический Unknown, не изменение queue outcome; authoritative state снова читается
только у Q2 owner. Неизвестный command outcome никогда не освобождает reservation.

Stop/pause проверяется перед phase и перед ordinary claim. Если pause пришла после
возможного submit, исходная phase завершается; затем новых phase/claims нет. Stop не
останавливает workers. Once — ровно один проход. На обычном продолжении и восстановлении
нужно сохранить original request/correction IDs и читать owner state; не повторять POST
или чужую Unknown operation. Новый singleton может сделать только поддержанную owner phase.
Старый PID/файл не доказывают завершение. При timeout штатного Stop сначала проверяется
исходный статус/lease; это не permission на kill или второй pool.

`pool.status` сохраняет прежние pid/updated/issues, добавляет source marker
`correctionSchedulingSource=wish-correction-dispatcher-source-v1`, cursor и bounded
`correctionPhase` (original identity, action, queued/executing/terminal/error, child PID,
request ID, stopObserved). Public status передаёт их внутри processor. Heartbeat updated
означает жизнь владельца, **не свежесть native facts**: sourceCheckedAt берётся только из
owner projection и не меняется от таймера. Source marker не installed/native Ready.

При отдельно разрешённой поставке/передаче владельца соблюдать existing Info/Stop/Start
контракт, дождаться освобождения original singleton lease/child terminal; не останавливать
worker sessions и не запускать второй ручной пул. Точный состав update/restart/registration
должен соответствовать адресному поручению и gates. Сам этот документ не разрешает
host/plugin install, OpenCode restart, ответы на permissions или real intents. UI compact
reasons/ordering принадлежат отдельному согласованному UI workflow; scheduler не задаёт
операторскую последовательность регистрации конкретных номеров.

## Q2 source: owner lifecycle, без включения dispatcher

Статус этого среза: исходники и частные проверки; не установленная возможность,
не разрешение на реальную регистрацию и не Q3. Владелец — существующие project queue
scripts: обязательный CLI guard нельзя оставить необязательному read-only плагину.
SessionManagement/G1 и его fingerprint/DTO/протокол не меняются. Нового UI нет.

После адресной Q1 регистрации поддерживаются `prepare-correction` и
`correction-delivery`. Обе операции требуют исходные `Id`, `Session`, обязательный
`ExpectedCorrection` (GUID текущего immutable intent), свежие `ExpectedHistoryCount`
и `ExpectedRevision` из `list`/`status` → `correction.revision`.

```powershell
# Только для отдельно разрешённого объекта после операционной проверки установки.
$row = & $cli list -Id $id
& $cli prepare-correction -Id $row.Id -Session $row.Session `
  -ExpectedCorrection $row.CorrectionIntent.correctionId `
  -ExpectedHistoryCount $row.History.Count -ExpectedRevision $row.Correction.revision -Json
# Снова читать row/CAS перед correction-delivery. Это не готовый запуск сейчас.
```

Capability `obsoleteCorrectionLifecycleSource=wish-obsolete-correction-lifecycle-v1`
означает **только source CLI**, не installed readiness/native lease/готовность всей
автономии. `obsoleteCorrectionRegistration` сохраняется. Caller не передаёт Ready,
facts JSON, delivery state, URL, native ID или подтверждение отправки. Audit approval
не является аутентификацией или машинным доказательством.

### Машинный допуск и transport

Под registry lock сохраняются исходные identity/history/revision/guards. HTTP идёт
**вне** lock; после него owner заново читает всю очередь и сравнивает CAS, actual Git
branch, владельца/сессию, исходную доставку/operations/lease и свежую policy resolution,
уникальность session, active≤3 / issued≤9 и свободный interchangeable slot. Старый edge
исключается адресно только в current Block этой попытки; общий dependency checker не
ослабляется. Original Block остаётся в immutable intent и audit event.

Используются только public caller-bound development-chat link/workturn/continuation
routes, fixed `http://127.0.0.1:5207`, без redirects/proxy/cookies или fallback к native.
Последовательная фаза ограничена двумя запросами и 65 секундами (GET≤30s, POST≤35s).
STJ разбирает ограниченный ответ (128KiB/depth16, конечные коллекции/строки), проверяет
ordinal duplicate names во всех объектах и точные JSON-типы. Remote ошибки — статические
диагностические коды. Missing/invalid/non-Idle/неполные pending sources не дают допуска.

Рабочий профиль link — текущий единственный normalized Attach writer: исходный writer
сохраняет `Normalize(directory)`, Read→Preview возвращает `Normalize(link.Directory)`.
Проверены четыре actual Normalize fixed points. Для fingerprint сохраняется **точная
возвращённая** `Session.Directory`, не NativeDirectory, caller path или дополнительно
нормализованная строка. Это не доказательство raw Directory произвольной legacy-записи:
target вне подтверждённого writer profile требует отдельной проверки/контракта, а не
догадки, миграции или изменения G1 hash. Real target в этом срезе не исследован.

### Публикация и одна отправка

Перед rename сохраняются стабильные request GUID, `msg_tg_cont_<Guid:N>`, точный текст,
directory/boundary/fingerprint и один blocked→active audit event. Filename остаётся
единственным владельцем статуса. `PublicationInterrupted` не допускает отправку:
повторный prepare с original GUID/CAS заново проверяет факты/guards и завершает **тот же**
rename/event/request, при необходимости выбирая свежий свободный слот. Изменённый
prepared boundary закрывает попытку локально без submit, не перепривязывает payload.

После actual active/Prepared delivery заново проверяет strict Idle/full pending/boundary
и старые guards/CAS, затем сохраняет Sending **до** POST. Только этот победитель может
один раз POST сохранённое тело. Любой последующий вызов при Sending/Unknown, включая
crash до фактического POST, делает только GET исходного receipt. Отсутствие/404/timeout/
Recorded/Submitting/неверная tuple остаются Unknown с reservation, не NotSent/retry.

Sent требует полного tuple/fingerprint binding, `ExactOriginalAccepted`, JSON boolean
MayExecute=true, известный proof source и корректное историческое ACK time. Оно монотонно
и означает **acceptance, не выполнение**. До реального owner transition/new owned
lifecycle отображается SentAwaitingOwnerProgress. Native Running/Idle/текст не создают
HandedOff. После Sent legal wait/block/finish/defer/cancel/lock-state сохраняют обычные
guards, а успешный owner progress отмечается audit handoff.

Known NotSent требует durable original Journal receipt, известного pre-submit code и
точного MayExecute=false. Owner завершает active→blocked с current Block=null, сохраняя
исходный intent/delivery/receipt. Обратный interrupted rename завершается один раз с тем
же event; пока filename active, слот занят. Local-no-submit closure сохраняет evidence.
Ни один из этих исходов не создаёт новую попытку автоматически.

Новая попытка после ClosedNotSent/ClosedLocalNotStarted — только новое адресное решение,
новый CorrectionId, `request-obsolete-correction -ExpectedCorrection <старый GUID>`,
свежий HistoryCount, archived ExpectedBlock и та же original identity/sole edge.
Старый attempt архивируется flat в CorrectionAttempts (до32), без копии всего task или
вложенных archives. Unknown не допускает replacement. Q1 cancel/defer Closed не
мигрируется. История/оригинальные ResumeDelivery/operations/resolutions не переписываются.

Сам Q2 не выбирает кандидатов: Q3 source loop описан выше. Нельзя объявлять source
готовым для реальных intents до независимой проверки и отдельной поставки/операционной
проверки. При unavailable/Invalid сохранять original IDs и evidence; не обходить owner,
не использовать legacy delivery, новый UUID, provider APIs или перезапуск как retry.

## Q1 baseline: только регистрация адресного obsolete-correction intent

Владелец — project queue `scripts/wishes.ps1`, не read-only плагин `wishes`,
не host/SessionManagement. Это **неинтегрированный backend source-контракт**:
не объявляет установленную capability, machine admission, доставку или whole queue readiness.
Реальные задачи не регистрировать до отдельной поставки/операционной проверки.
Человек отдельно подтверждает адресное решение; `Session` и `ApprovalReference` — audit
в существующей same-user CLI trust boundary, не аутентификация/доказательство Ready.

```powershell
& $cli request-obsolete-correction -Id $task.Id -Session $task.Session `
  -ExpectedBlock $task.Block.id -ExpectedHistoryCount $task.History.Count `
  -ExpectedObsoleteDependency $obsoleteId -CorrectionId $correctionId `
  -ProjectId $projectId -ExternalLinkId $externalLinkId `
  -ApprovalReference '<адресное решение человека, до 512>' -Reason '<причина, до 2000>' -Json
```

Все параметры обязательны явно; GUID непустые. Под registry.lock нужны blocked,
wish-dependency/32hexBlock, ровно один integer edge к ожидаемой obsolete dependency,
не self/cycle/missing, свежий History CAS/последовательная история, исходные owner/session/
canonical worktree/фактическая branch, отсутствие WaitReturnState. Dependency может
быть Pending: Ready не требуется и не подменяется. Исходные operation/quiescence/
OwnerResolution и delivery guards остаются, неизвестную команду нельзя повторить
под новым UUID. Ошибка ведёт к original inspect/reconcile/поддержанному owner решению,
не к LLM-обходу. Native Idle/pending здесь намеренно НЕ проверяются: регистрация
не допускает выполнение и может происходить при Running без продолжения сессии.
Project/Link — только сохранённая адресация запроса, ещё НЕ проверенное подключение.

В той же записи сохраняются immutable `CorrectionIntent` (`wish-obsolete-correction-intent-v1`)
с полным отдельным `archiveOriginalBlock`, original identity, адресами и audit; отдельно
`CorrectionAdmission` contract `wish-obsolete-correction-registration-v1`, state Requested,
admitted=false/checkedAt=null/reason RegistrationOnly. Нет CorrectionDelivery/requestGUID/
native ID/prompt и не используется ResumeDelivery. Одна новая blocked→blocked History запись
`correctionRegistration` сохраняет CorrectionId/source identity/CAS. Block/status/Agent/
исторический префикс/описание/receipts не переписываются. Depth32 bounded serialization
отказывает вместо silent truncation. Exact GUID+original payload replay возвращает original
intent до проверки изменившегося из-за регистрации History count; другой payload/GUID
не перезаписывает существующий intent. Q1 хранит один intent, включая закрытый: новая
регистрация поверх его истории не поддерживается, обычные действия после закрытия доступны.

Ранний owner guard идёт сразу после task lookup и в общем transition guard: Requested
запрещает resume/prepare-resume/delivery/lock-state/observe-block и прочие обходящие
ранние mutators. list/status/check-block и original inspect/reconcile/resolve остаются
доступны в прежних правах/guards; это НЕ correction admission. Настоящий вопрос через
wait сохраняет blocked return state; resume после ответа возвращает blocked, не active.
Автоматический wait лишь из-за pending intent не создаётся. Явный defer/cancel с причиной
сначала проходит обычные guards и одним событием закрывает Requested (Closed, admitted=false),
не удаляя intent. Closed не блокирует обычные переходы навечно. Malformed persisted intent
даёт Invalid/fail-closed, не truthyReady.

list явно включает CorrectionIntent/Admission/nullDelivery и Correction diagnostics.
status сохраняет wish-queue-status-v1 и source capability
`obsoleteCorrectionRegistration=wish-obsolete-correction-registration-v1` — **registration ONLY**.
Показывает Requested/not-admitted и конкретный nextAction; original block observation может
дать Ready только старой зависимости, не intent. Чтение не сохраняет observation/checkedAt.
UI/dispatcher не меняются. Тест: `tests/wishes-obsolete-correction-smoke.ps1` только под
invoke-verify/своим SessionId, на собственном temp Git/queue, без native engine.

Q2 ещё нужен protected public link read для EXACT storedDirectory (не произвольный user input),
подготовка/доставка через G1 и CAS publication/recovery; Q3 — fair dispatcher/machine-only
admission. Ни одного из этих действий Q1 не реализует и не разрешает. Sent по-прежнему
означает acceptance, не Done. Установка/интеграция/real registrations — отдельные этапы.

Статус18Dec2026: **source и OpenCode0.3.0 проверены**; итоговый dispatcher handoff
и локальная интеграция выполняются штатным `finish` (receipt вне worktree).
Владелец данных и переходов — `scripts/wishes.ps1`. Исполнители №9/10 не
переводятся автоматически на новый сценарий и сохраняют своё владение.

## Согласованная граница

Пользователь подтвердил `blocked`, `deferred`, `cancelled`, расширение публичной
read-only проекции и минимальный lifecycle общего build/update wrapper.
`waiting` по-прежнему означает ожидание ответа человека.

Обратное давление: не более3 active и9 выданных исполнений вместе с blocked
ресурсными командами. Dependency-only ожидание без живой команды в issued-лимит
не входит. Проверка атомарна у владельца claim/resume/prepare-resume; dispatcher
также ограничивает выдачу новых задач. Возврат уже учтённой ресурсной команды
не создаёт новую reservation. При заполнении лимита нужно дождаться исходной
команды либо явно отложить ещё ожидающую; создавать второй wrapper нельзя.

Отдельные виды блокировки:

- интеграция зависимых задач в main;
- ожидание исходной заявки `build-test.lock`;
- ожидание исходной заявки `todograph-update.lock`, включая последующий build.

Наличие файла, старый PID, исчезновение FIFO ticket и неизвестный ответ не
доказывают разблокировку. Нельзя повторно создать сессию, заявку или команду,
удалить locks, остановить чужие процессы или снять permissions.

## Source: переходы владельца

```powershell
./scripts/wishes.ps1 block -Id 42 -Session ses_owner -Reason 'Ожидается интеграция №41' -DependsOn 41
./scripts/wishes.ps1 check-block -Id 42 -Json
./scripts/wishes.ps1 list -Id 42 -Json
./scripts/wishes.ps1 resume -Id 42 -Session ses_owner -ExpectedBlock '<Block.id из list>'
./scripts/wishes.ps1 defer -Id 42 -Session ses_owner -Reason 'Отложено человеком'
./scripts/wishes.ps1 cancel -Id 42 -Session ses_owner -Reason 'Отменено человеком'
```

`block` сохраняет причину, revision ID и от 1 до 32 уникальных зависимостей.
Self, cycle, missing и заведомо неинтегрируемые historical/cancelled зависимости
не разрешают продолжение. Проверка интеграции требует `done`, точного commit SHA
и его принадлежности текущей main. Глубина reachable graph ограничена 64.
Ошибка Git/отсутствие main — `Unknown`, не `Ready`.

`resume` повторяет проверку под registry lock, сверяет revision, исходные
session/worktree/branch и свободный слот. Для pool-1/2/3 действует взаимозаменяемый
admission №34 ниже: agent — назначение слота, не identity владельца native chat.
Не перезаписывает dirty worktree.
`deferred` не запускается автоматически; `cancelled` терминален, но не удаляет
worktree, историю и не останавливает native-сессию. Старые записи не мигрируются
массово. Новые переходы дописываются в `History`; repeated identical block
сохраняет прежний ID и не дублирует событие.

Вопрос из dependency-blocked можно перевести в `waiting`: после ответа `resume`
возвращает прежний `blocked`, а не игнорирует зависимость. Циклы проверяются и
через это состояние возврата. Для ещё живой ресурсной команды сначала нужен
явный defer/cancel и завершение её wrapper; `wait` не останавливает команду.

Статусные `wait/block/defer/cancel/resume/prepare-resume/finish`, включая возврат
в прежний `blocked/deferred` после вопроса, проверяют исходные Executing/Delegating
операции под registry lock независимо от текущего статуса. Нужна сохранённая и
свежая quiescence-сверка либо действующее адресное OwnerResolution; исторический
статус/решение не отменяет проверку. Prepared/Sending/Unknown доставки также нельзя
обойти сменой статуса. Отказ не меняет task metadata; следующий шаг — сверка
исходного ID, не повтор команды. Допустимый dependency block не разрешает исполнение.

### Явное включение deferred в автоожидание зависимости

Обычный `block` по-прежнему отвергает `deferred`. Узкий opt-in существует только
для нового адресного решения человека: вернуть конкретную отложенную задачу
исходному владельцу в автоматическое ожидание **новой Pending зависимости**,
когда прежняя wish-dependency уже **Ready**. Флаг — подтверждение оператора,
не доказательство согласия и не разрешение на выполнение отложенной работы.
Не применять его к произвольной ручной отсрочке или для обхода недоступного
native/pending API. Переход не проверяет native idle/pending и не объявляет их пустыми:
он не допускает исполнение, не резервирует слот и не отправляет prompt.

После адресного согласия перечитайте фактический canonical `list`, убедитесь в
поддержке параметров его установленным скриптом, затем выполните один переход:

```powershell
$task = @(& $cli list -Id 42 -Json | ConvertFrom-Json)[0]
& $cli block -Id 42 -Session $task.Session -EnrollDeferredForAutoResume `
  -ExpectedBlock $task.Block.id -ExpectedHistoryCount (@($task.History).Count) `
  -DependsOn 41 -Reason '<актуальное адресное решение человека и причина>'
```

Под существующим registry lock проверяются strict deferred, прежний
wish-dependency Block ID, обязательный ExpectedHistoryCount (пропуск отличается
от нуля), непрерывность/формат History и соответствие последнего события текущим
StateReason/session/Block. Исходные worktree/branch и фактическая Git-ветка сверяются
независимо от OwnerResolution. Старые зависимости заново должны дать Ready,
новые — Pending без cycle/self/missing/ошибок Git. Resource block, legacy/неполная
история, stale CAS, live/Unknown операции, lease/read errors, неизвестное состояние
управления, Prepared/Sending/Unknown delivery запрещают этот opt-in. Dirty source
worktree не стирается; исходный владелец, receipts и прежняя доставка сохраняются.

Один успешный вызов сразу сохраняет `blocked` с новым Block ID и ровно одним
событием History. В `History[-1].deferredEnrollment` находятся expectedHistoryCount,
previousStateReason, полный previousBlock и свежий previousDependencyCheck.
Префикс истории, LockOperations/OperationResolutions/OperationReconciliations и
ResumeDelivery не переписываются; старый message ID не привязывается к новому block.
Runtime continuation остаётся прежней: интеграция dependency commit в main,
original identity, native idle/pending, delivery и admission 3 active / 9 issued.

После неизвестного ответа сначала `list`/`status` и история: старый CAS не позволяет
второе событие, конкурентные вызовы с одним CAS имеют не более одного победителя.
Новая отсрочка с изменённой причиной увеличивает History даже при прежнем Block ID
и делает старый CAS недействительным, включая возврат к прежней причине. Но
идентичный defer с той же причиной может не записать событие: ExpectedHistoryCount
не является полным revision или доказательством неизменности намерения человека.
При устаревшем решении нужно новое адресное согласие, не автоматический retry.
Если canonical CLI ещё не поддерживает параметры, история legacy или проверка
недоступна — сохранить deferred и объяснить блокировку; не обходить её через active,
ручную правку registry, другой CLI/provider или повтор исходной Unknown-команды.

Read-only `list`/`status` включают block metadata; `status` сохраняет имя
`wish-queue-status-v1` и добавляет counts blocked/deferred/cancelled.
Существующий TodoGraph reader использует JSON object и прежний discriminator;
без фильтра новые строки передаются без изменения его runtime/package.

## Source: dispatcher и доставка

Singleton dispatcher проверяет blocked раньше новых claim. Нужны правильная
исходная session/location, native idle, отсутствие form/permission/inbox,
неизменный idle-message, проверенные зависимости и свободный agent slot.
`prepare-resume` повторяет registry/identity/dependency admission атомарно.
Сначала durable `ResumeDelivery` с caller-assigned `msg_` ID, затем одна передача
prompt. Новая сессия или worktree при продолжении не создаются.

Перед входом в transport отдельно сохраняется `Sending`. После потери ответа/
перезапуска Sending/Unknown — только чтение исходного message/inbox ID, без
нового POST. Пока выполнение не исключено, слот сохраняется; это не обычное
бесполезное ожидание подтверждённой зависимости. Crash в `Prepared` доказывает,
что transport ещё не вызывался: после повторной native-проверки новый singleton
owner может выполнить **первую** передачу с тем же ID. Если до передачи сессия
изменилась, `NotSent` переводит задачу в waiting с понятной причиной. После
Sending/Unknown переход в NotSent запрещён — неопределённость не скрывается.

Первоначальный и resume prompt передают canonical CLI, block/check-block,
разницу с waiting, ограничения и повторную проверку до работы. Старые активные
сессии №9/10 не получают новых prompt от этой доработки.

## Source: lifecycle общих wrappers

`workspace-operation-v1` публикует receipt исходной заявки с отдельным живым
дескриптором: request/session/process identity, original command, resource path,
parentRequestId, phase, FIFO position/count, timestamps, terminal exitCode.
Фазы: Created → Queued/Acquired → Delegating/Executing → Completed/Failed.
Публичный `status.capabilities.lockLifecycle` согласует поддержку с canonical
owner. Новый wrapper в worktree не записывает новые статусы через прежнюю main.

`invoke-verify`, `invoke-update` и shared gate `invoke-plugin-update` используют
тот же FIFO и locks. Registry callback выполняется **после** освобождения FIFO
guard. Ожидание освобождает исполнительский слот, но не закрывает исходную
заявку/процесс. После получения ресурса wrapper заново получает допуск слота;
до этого команда не выполняется. При admission №34 свободный слот может отличаться
от прежнего; исходный wrapper/request/команда не заменяются. Другая ещё выполняющаяся команда той же задачи
не позволяет освободить её слот. Nested update держит прежний update lease,
связь родителя с build/test request и прежний порядок lock acquisition.

defer/cancel ещё ожидающей команды приводит к завершению только её собственного
wrapper без исполнения. Уже выполняющуюся команду статус не останавливает;
переход требует сначала проверить её результат. После подтверждённого terminal
lifecycle возможно явное `resume -ExpectedBlock`, без повтора старой команды.

Read-only observation не удаляет tickets/locks. Позиция имеет собственное
`queueObservedAt`; владелец подтверждается live operation lease и start-time
identity. Shared metadata — только последний участник, не полный список:
после его ухода оставшийся shared lease не приписывается старому PID.
Crash/dead receipt/ошибка доступа — Unknown, не автоматическая разблокировка.
Историю операций хранит owner; лимит 256 записей на задачу, command до 32768
символов, receipt до 64KiB. Queued callback coalesces неизменный снимок до 2 секунд.

Windows PowerShell5.1 остаётся допустимым wrapper host: helper UTF8 BOM,
typed owner CLI вызывается через PowerShell7.5+. Требование7.5 к самой очереди
не изменено. Проверены и generic PS5 FIFO, и PS5 queued wish callback.

## Взаимозаменяемые слоты — №34

Source capability `executorAdmission=interchangeable-slots-v1` относится только
к **одному текущему dispatcher и трём слотам pool-1/2/3**. Это согласованная
граница пользовательского «любой свободный пул», не запуск независимых пулов
AInbox/TranslationWorkbench и не объединение проектных очередей №27/33.

`resume`, `prepare-resume` и возврат original resource wrapper через
`lock-state/Acquired` выбирают свободный слот под существующим `registry.lock`:
прежний, если свободен, иначе первый свободный pool-1/2/3. Общий предел остаётся
3 active / 9 issued. Non-pool historical assignments автоматически не переносятся.
Отдельный процессный semaphore не вводится: он не охватил бы разные CLI/wrapper
процессы и не заменил бы durable task reservation и lifecycle доставки.

Все прежние owner/dependency/worktree/branch/operation/delivery guards остаются.
Native idle/form/permission/inbox и повторный idle-message проверяются dispatcher
как прежде; ручной `resume` не отправляет prompt и не даёт разрешения на действие.
Выбор Agent — внутри owner, не доверенный параметр потребителя. Конкурентный
второй resume той же active session отвергается; другой task не может занять тот
же слот или превысить общий предел. При полном admission задача/receipts не
переписываются; живой Acquired-wrapper ждёт, не повторяя команду.

В той же записи перехода `History[].slotTransfer` фиксирует `from`, `to`, `reason`,
`operation`; прежняя история не мигрируется. Native session, dirty worktree,
ветка, Block/dependencies и исходные message/operation IDs сохраняются. Prepared,
Sending и Unknown delivery не передаются/не освобождаются ради смены слота.
Для resource return не создаётся prompt. Для dependency continuation сохраняется
прежняя единственная доставка после persisted Prepared/Sending; смена слота не
добавляет второе сообщение. WatchWish/reminder №31 и owner-resolution handoff №35
не меняются. Текущий статус/слот виден в прежней read-only проекции; новый UI не нужен.

Повтор только на собственных fixtures:

```powershell
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/wishes-slot-admission-smoke.ps1; if ($?) { & ./tests/wishes-blocked-smoke.ps1 }; if ($?) { & ./tests/wishes-lock-lifecycle-smoke.ps1 }; if ($?) { & ./tests/wishes-transition-guards-smoke.ps1 }'
```

Multi-process fixture проверяет одну continuation и последнее место для разных
задач; dispatcher fixture — busy/pending, прежний занятый слот, единственную
доставку и restart/Unknown; wrapper fixture — настоящий FIFO, полный admission,
освобождение другого слота и единственное исполнение исходной команды. Это
операционные fixture-проверки, не тестовые назначения/prompts реальным задачам.

## Проверка TUI (история №13)

### Актуальная read-only проекция зависимостей — №22 (source)

`status -Json` с capability `dependencyObservation=wish-dependencies-v1`
возвращает свежие `block.observation.pendingIds` и `integratedIds` для
`wish-dependency`. Проверка выполняется единственным owner checker по полному
снимку реестра, даже при фильтре/пагинации, с прежним критерием `done` плюс
точный commit в текущей main. Плагин не читает реестр и не проверяет Git сам.

- `Pending`: pendingIds — только ещё не интегрированные исходные зависимости,
  integratedIds — подтверждённые. `Ready`: pendingIds пуст, но запуск не доказан.
- `Unknown`: оба поля null, не успешные пустые массивы. Причина и следующий шаг
  остаются в message/nextAction; локализованный message не является machine API.
- Original dependsOn, UUID/reason/createdAt, History, task status и сохранённое
  наблюдение не переписываются чтением. Admission/check-block сохраняют прежнюю
  форму ответа и все прежние проверки; dispatcher не меняется.
- Правая очередь выводит только pending IDs; подробности — исходный список и
  подтверждённые integrated. При Unknown сохраняется последнее успешное
  подтверждение в памяти открытого представления с его прежним временем, явно
  не как текущий допуск. После открытия заново истина запрашивается у владельца.
- Ошибка всего owner read сохраняет готовую страницу, выбор и время успеха.
  Старый владелец без типизированных IDs не даёт оснований показывать исторический
  dependsOn как актуальное ожидание: требуется обновить очередь/владельца.

Проверки через `invoke-verify.ps1` со своим SessionId:

```powershell
& ./tests/wishes-dependency-view-smoke.ps1
node --test opencode/plugins/wishes/test/*.test.mjs
node tests/OpenCodeWishes/dependency-view-tui.mjs artifacts/my-new-dependency-proof
```

Последний runner — собственный контролируемый fixture в настоящем maximized
native TUI, не установленный RPC и не реальные задачи №17/18/19. Он не отправляет
prompt. Проверку установленного пакета и canonical capability фиксировать отдельно;
наличие source и успешная сборка не означают, что обновление установлено.

Source boy-scout-wishes0.3.0 прошёл actual maximized native TUI в отдельном own
Git/CLI/FIFO fixture (`artifacts/wishes-blocked-tui-r3/result.json`). Renderer —
тот же exported setup без production fixture options или новых RPC writes;
test-only adapter соединяет его с настоящим CLI own repo. Global plugin скрыт
в этом другом Git-проекте. Создана одна собственная idle native-сессия на прогон,
без prompt/LLM; реальные №9/10 и production registry не менялись.

Проверены dependency/FIFO/source request/confirmed holder, независимая ошибка
native preview, last-good при ошибке очереди и локальный retry, crash собственного
waiter → Unknown, defer/cancel с причиной, фильтр, sidebar и переход в сохранённую
сессию без нового user message. PNG fifo/last-good-error/dependency/sidebar/
unknown/deferred/cancelled просмотрены. Исправлены неподдерживаемый новый glyph
и ложная подсказка о неопубликованной причине. R2 не засчитан: runner dispatch
не получил focus панели; R3 явно восстанавливает его штатной командой open.

```powershell
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/OpenCodeWishes/blocked-tui.mjs artifacts/my-new-blocked-tui-proof'
```

Existing proof directory повторно не используется; прежний неопределённый прогон
сначала сверяется. Это actual renderer/owner/locks, но **не** installed RPC:
установка и её read-only runtime proof фиксируются отдельно.

## Завершение №13

- Проверка установленного TUI/RPC и финальные регрессии после main выполнены.
- Поставка scripts: canonical graceful Stop → local finish/FF → canonical Start.
  Не второй dispatcher; agent sessions и ownership других задач не меняются.
  Итоговый JSON/новый PID и совпадение source hashes сохраняются рядом с evidence.

TodoGraph wishes1.0.2 и API/host не обновляются этой задачей. Собственный source
OpenCode0.3.0 сохранён в этом репозитории; package установлен независимо от
кода dispatcher. До финального handoff runtime dispatcher ещё прежний; actual handoff
подтверждается только сохранённой receipt, не одним наличием нового файла.

## Повтор проверки

```powershell
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/wishes-blocked-smoke.ps1; if ($?) { & ./tests/wishes-smoke.ps1 }; if ($?) { & ./tests/wish-pool-status-smoke.ps1 }'
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/wishes-lock-lifecycle-smoke.ps1'
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/workspace-lock-smoke.mjs; if ($LASTEXITCODE -eq 0) { node tests/plugin-update-lock-smoke.mjs }'
```

Тесты создают собственные Git repo/queue/worktree и mock native API; production
задачи/сессии не меняются. Новый owner test проверяет actual finish dependency,
cycles/self/missing, ownership, занятый слот, stale revision, сохранение dirty
worktree и истории, defer/cancel, новый pwsh process и read-only проекцию.
Actual dispatcher fixture проверяет question gate, потерянный ответ, исходный
message ID, reconciliation без второго POST, recovery первой передачи после
pre-send crash, NotSent при изменившейся сессии и запрет retry/NotSent после
Sending. Lock fixture
запускает реальные wrappers/процессы только в own repo: two-waiter FIFO,
confirmed owner, cancellation/defer, занятый agent slot после acquisition,
nested update, shared entrant/departure, crashed own waiter и stale metadata.

Последний targeted PASS: `artifacts/wishes-lock-proof/d94d8fd29f864ea29b6208ab390c5850`,
`artifacts/wishes-blocked-proof/1eca68d3051547fcb831f551f942159a`,
`artifacts/wish-pool-status-proof/c261441f452a49a29cf6ee42b4d4a253`.
Существующие generic workspace/plugin-lock regressions также PASS; запуск с
маленьким120s tool timeout был остановлен, не засчитывается. Полный повтор с
300s прошёл; plugin evidence `artifacts/plugin-update-lock-smoke-manrIH`.

Обновлённый dispatcher recovery PASS:
`artifacts/wishes-blocked-proof/46e9ac777426480b802ac9ddc63f7091`.
Toolchain установлен только после отдельного «Да» пользователя, локально через
`npm ci --ignore-scripts`, без изменения lockfile/версий.13 Node tests и build
GUI artifact PASS; это **не** проверка реального TUI. Source TUI всё ещё0.2.8,
новая версия/установка пока не выполнены. npm сообщил20 dev-toolchain advisories
(16moderate/1high/3critical); отдельный отчёт
`BSR-949970fbea7fc16115f53f4e3b2e062d`, без audit fix/upgrade.

## Установка0.3.0 и история блокировки визуальной проверки

17Dec2026 установлен immutable OpenCode package:
`C:/Users/denis.aktuganov/AppData/Local/boy-scout-opencode/wishes/0.3.0-a0ee77b5a5e4fbf6`,
fingerprint `a0ee77b5a5e4fbf6c231fc90b13949f5f824aa32a85477b09542ef403cbf1644`.
Штатный installer заменил только прежнюю точную запись0.2.8; shared service не
перезапускался. Actual installed RPC PASS:
`artifacts/opencode-wishes-rpc-0.3.0/result.json`: version/fingerprint, own saved
session13 Running, caller location binding, foreign refusal и неизменность
production tasks/dispatcher PID86900. Это не полный UI PASS.

Installed TUI достиг реального кадра с живой очередью, но R1–R4 не прошли
foreground guard перед первым PNG. Все собственные клиенты закрыты штатно,
чужие окна не захватывались. Отдельная пустая native fixture-сессия
`ses_d7b7a0b96ffe8HBrjI3mTXaYy0` создана один раз, без prompt/модели; для повтора
использовать её же, не создавать новую. Source fixture R3 с PNG ранее прошёл.

Read-only OS diagnostic17Dec15:07:45Z подтвердил foreground **LockApp**, PID16668,
HWND4136068, inputDesktop Default. Это экран блокировки Windows, не отказ plugin
RPC или сборки. AppActivate не помог; пробная COM-ветка удалена как ненужная.
Не отключать экран/защиту и не подменять снимок кадром renderer. Нужна ручная
разблокировка Windows, затем обычный rerun installed-current-tui в новом proof
directory с уже сохранённой fixture session.17Dec задача была переведена в waiting.

После main ff4665b (интегрирована без конфликтов) весь final backend/wrapper/
plugin regression +13Node/check:tui/build PASS: blocked proof
`b9c72030c64745a187a41903a26fd009`, lifecycle `3caeffafbb5b42d7b980fd73d116f26f`,
status `1c1caa7ae88e439ebe4305904cfc6a5b`, plugin-lock smoke `hGmKLt`.
Dispatcher source в main ещё прежний; singleton handoff и finish **не** выполнялись.

18Dec07:02Z actual installed TUI0.3.0 **PASS**:
`artifacts/opencode-wishes-installed-tui-0.3.0-r5/result.json`. Без новой сессии,
переустановки, fixture injection и user message; real queue/sidebar/new status
filters/Escape в maximized native console. Три PNG просмотрены в OpenCode.
LockApp больше не блокирует проверку. Core/wrapper/13Node/TSX и новые pre-use
инструкции повторно PASS после main4dfe491; agent-continuation smoke также PASS.

Сохраняемый комплект до удаления worktree:
`%LOCALAPPDATA%/boy-scout-opencode/evidence/wish-000013-0.3.0`.
В нём source fixture proof/7PNG, installed RPC/TUI proof/3PNG, результаты latest
owner/lifecycle/status tests и финальная handoff receipt. Test code остаётся
в Git; generated packages/node_modules/runtime registry в коммиты не входят.
GUI/Web, login/reboot и настоящие пользовательские build/update commands ради
теста не запускались. Не выдавать эти пути за проверенные.

Финальная регрессия18Dec после issued-budget hardening PASS: issued
`a022854b58cb4176aed2df2596a04335`, owner `72d241046e774197a808b1d1238db75c`,
lifecycle `1f7b7a0e487f4c84b419a46781b740b0`, status
`30ca1ddaa2b54130857a2ce03d72a829`, original wishes smoke. Issued fixture
проверяет полный лимит без native create/prompt, ровно одну выдачу после defer
и отказ ручного resume при полном лимите. Предыдущий сбой assertions был в
script-scope числовых test counters; общий mutable call list устраняет его,
не меняя production admission ради теста.

## Уточнение пользователя18Dec: не простаивать при LockApp

Блокировка рабочего стола задерживает только интерактивную проверку и снимки.
Доступные разрешённые шаги этой же задачи продолжаются; UI-остаток сохраняется
отдельно, не объявляется проверенным. Если независимых шагов больше нет, слот
освобождается штатно с конкретной причиной восстановления. Чужие задачи не
подхватываются и guards не обходятся. Правило передаётся исполнителю в AGENTS.md.
При восстановлении18Dec07:00Z foreground WindowsTerminal, не LockApp; installed
проверка повторяется с прежней fixture-сессией, без повторной установки пакета.
