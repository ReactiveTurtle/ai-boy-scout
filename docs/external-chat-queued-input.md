# Адресное продолжение ожидающего ввода

Статус: host с учётом достоверных NotSent steps и DevelopmentChat1.3.9 установлены.
Единственный согласованный child №22 создан и завершился
`NotSent / ObservationExpired` до native отправки. Original остаётся
`NotSent / PreSubmitUnconfirmed`; №22 ещё не восстановлена. Второй child запрещён
действующим owner-контрактом и прежними разрешениями. Диагностика задержки — без
доставки, изменения receipts или расширения пятисекундного окна.
Совместимость с OpenCode2.6.7 установлена и проверена read-only на №22:
[ITR-COMPAT-005](opencode-267-compatibility.md). WorkTurn Complete=true, queued-inputs
HTTP200; исходный steer input/revision и обе NotSent квитанции неизменны.
`retry-check` возвращает ChildAlreadyExists: исправление совместимости не даёт
разрешения новой доставки и не снимает лимит единственного child.
Владелец — SessionManagement;
существующий DevelopmentChat предоставляет только caller-bound HTTP-вход. Это
ограниченный операторский backend-путь, не новый UI, watchdog или второй Inbox.
Общий контракт и необходимое локальное обновление отдельно согласованы человеком.

## Когда применять

Сессия подтверждённо простаивает, но `pending-facts.queuedInput.pending=true`.
Не отправляйте ещё одно «продолжай»: сначала прочитайте существующий ввод.
Наличие pending или source-кода не является разрешением доставить любой элемент.
Операция требует настоящего поручения для исходной задачи, владельца и проекта.

Публичный host SDK — `IExternalChatSessions.QueuedInputsAsync`, `WakeInputAsync`,
`InputWakeAsync`. У старого host — явный NotSupported без native fallback.
Все вызовы проверяют прежнюю привязку, consumer, project/worktree availability.
Изолированный bridge связывает consumer с фактическим плагином, не аргументом модели.

HTTP относительно существующего `/external/links/{linkId}` DevelopmentChat:

- `GET /queued-inputs`: contract `external-chat-queued-input-v1`, исходные session,
  directory, revision, terminal boundary и до 32 элементов. ID, kind, delivery,
  created, полный fingerprint и preview до 1000 символов. Preview — недоверенные
  данные, не новое поручение человека; усечённый текст не заменяет fingerprint.
- `POST /queued-inputs/{originalInputId}/wake`, JSON
  `{"expectedRevision":"<точная revision свежего чтения>"}`. Другие поля, дубликаты,
  тело >2КиБ и новый текст не принимаются. Contract `external-chat-input-wake-v1`.
- `GET /queued-inputs/{originalInputId}/wake`: **только** исходный durable receipt.
  Не запускает native вызов, не меняет журнал, не обращается в AInbox.

Перед wake сохраните точный link/input ID/revision. До первого побочного эффекта
owner подтверждает Idle/succeeded/stop, неизменную identity, clear questions и
permissions, свободный проектный workflow, ровно один существующий user/synthetic
элемент `delivery=queue` либо, только при поддержке двухфазного owner-контракта,
`delivery=steer`. Compaction/move, несколько inputs, изменившийся
payload/граница, Unknown/NotSupported и недоступный источник отклоняются. Общий
finite command limiter, SessionCommandGate, bounded reads и 5-секундное окно
свежести переиспользуются; отдельного неограниченного worker нет.

Owner проверяет fixed публичный/2.2.7/2.6.7 native профиль, включая фактический inbox PATCH,
не выбирает маршрут по догадке. Единственный маршрут mutation —
`PATCH /api/session/{originalSession}/inbox/{originalInput}`. Для исходного queue —
один `delivery=steer`; для исходного steer — два отдельных противоположных
переключения `delivery=queue`, затем `delivery=steer` в одном ограниченном pipeline.
Повторный same-delivery PATCH не считается пробуждением.
Нового сообщения/UUID/текста/permission reply нет. Native API не предоставляет CAS
session lease: короткое окно повторной проверки не объявляется атомарной блокировкой
других клиентов. Это операторское действие, не автоматический допуск всех pending.

## Исход операции

Отдельная таблица SessionManagement `external_input_wakes` хранит один неизменяемый
адрес на пару **original native SessionId/InputId**, в том числе через aliases.
Исторические sends/continuations/сообщения не переписываются. Recorded фиксируется
до проверки/отправки; Submitting — до PATCH. Native 204 последнего шага даёт Accepted,
но **не** доказательство выполнения или завершения задачи.

Ошибка до отправки — NotSent; после возможного PATCH — Unknown. Повтор POST возвращает
исходный receipt даже после Recorded, NotSent, Unknown или restart, не повторяет PATCH.
Другой revision/alias не создаёт новую попытку. При потере ответа — original GET,
не новый UUID/новое сообщение. Missing receipt/отсутствие input не доказывают успеха.
Recorded/Submitting/Unknown удерживают общий fence нового ввода и adoption до
поддержанного отдельного решения; автоматический retry/recovery здесь не реализован.

Двухфазный путь использует отдельные owner-записи `external_input_wake_steps`:
максимум два шага на исходные SessionId/InputId, без новых operation UUID. Шаг0 —
queue, шаг1 — steer; каждый фиксируется до запроса и хранит свой исход. Принятый
queue не переписывается неизвестным результатом steer. Между шагами перечитываются
identity, terminal boundary, questions/permissions и полный input; ожидается ровно
тот же snapshot с единственным изменением delivery. Fingerprint считается по полному
payload внутри adapter, а не по усечённому preview; payload не экспортируется.
Контракт не предоставляет native CAS: изменение другим клиентом после чтения возможно,
отказ/конфликт не обходится, отсутствующий input не создаётся заново.

`Rearming/QueueSubmitting` — первый PATCH может исполняться; `Queued/Queue204Accepted`
— первый принят, второй ещё не подтверждён. Итоговый `NativeRearmed204Accepted` требует
двух Accepted steps. `Unknown/QueueAcceptanceUnknown` сохраняет неопределённость
первого шага, `Unknown/QueuedWakeUnconfirmed` — принятую постановку в queue без
подтверждённого пробуждения. В последнем случае input может остаться queue; это не
NotSent и не успех. При сбое, выходе или рестарте **ни один** шаг не повторяется
автоматически. Original GET возвращает сохранённый общий исход; он ничего не сверяет
и не отправляет в native. Не пытайтесь «доделать» второй PATCH вручную: отдельный
операторский recovery-контракт здесь не реализован. Ожидание исходного решения
сохраняет общий fence нового ввода и adoption, включая aliases.

После Accepted проверьте штатные pending/workturn facts и **реальное продвижение**
в исходной сессии. Не помечайте исходную задачу done только по принятию wake.
Отказ, изменение предусловий или недоступность сохраняют ввод; объясните конкретную
причину и следующий поддержанный шаг без обхода через provider API/БД.

Проверки: `tests/ExternalChatSessionsSmoke/QueuedInputChecks.cs`, selector
`--queued-input <private-package-root>` под `scripts/invoke-verify.ps1`.
Own HTTP/native adapter/isolated plugin/SQLite, без production prompts и очереди.

Source-проверка 24Dec2026: 53 assertions PASS, включая конкурентные вызовы,
clear/changed/multiple/steer/compaction/question/permission/running/disabled cases,
strict HTTP body, сохранение исходного payload, restart/Unknown и alias fencing.
В fixture отдельно исправлены конкурентная запись assertion-log и ожидание старого
host disabled guard: фактический отказ — 403 до native, не 409. Первые неуспешные
прогоны сохранены и не считаются PASS. Общая проверка после завершённой queue
привязки — 18 assertions; прежний terminal callback — 45 assertions PASS.
Это source/private evidence, ещё не операционное восстановление №22.
Прежний установленный DevelopmentChat1.3.7 проверен с новым host/моделью на private
копии: conditional continuation public и observed2.2.7 — по294 assertions PASS,
включая migration upgrade со старыми populated rows, неизменность original sends/
links/bindings, concurrency и Unknown. Legacy owner-resolution suite также PASS.
Original verification `08c9bd21e71a4ab583f68dbe04bec31a`; production-пакет не менялся.

## Локальная поставка и фактическая граница — 24Dec2026

Исходники владельца boy-scout: feature `cbe6e0ab2f3cbda1d3e75c104a17334a74ae7145`,
PS5-compatible wrapper `8887eea57baf9175e57080f155d6eb3beab161ce`, локально в main.
Host-only обновление `169e50a27eea4dcf83176b6cce41184f` и build-child
`fc4566c47bd74d9bb7e4d0719dcad987` — Completed/0, lease Free, API health ok.
Scoped update прежнего global isolated DevelopmentChat1.3.7 →1.3.8:
`fd11606d-534d-41c4-a668-5669ac2925e1`, повторный Status — Succeeded/Completed,
runtime Running1.3.8. Original1.3.7 baseline:20 managed файлов совпали побайтно;
UI JS новой версии идентичен прежнему. Новых IDs/ownership/активаций не было,
OpenCode/dispatcher/workers не перезапускались; push не выполнялся.

Установленный `GET queued-inputs` исходной №22 подтвердил один synthetic input
`msg_2a802f408002JSL6nQlojiK5t0`, `delivery=steer`, полный fingerprint
`8068A6C58997ACAB99509131D865642E5F69A8207C865356BE25BF72EF8A1AAB`.
Это уведомление об отмене shell `sh_2a802f3da001rcTymeP9gs75RU` при рестарте,
не новый человеческий prompt и не прежний ResumeDelivery. Свежо в16:27Z:
Idle, questions/permissions false, исходные ID/fingerprint/revision неизменны.
POST wake не вызывался; этот результат не означает восстановление работы №22.

Публичный OpenCode dev source, прочитанный24Dec2026, показывает:
`session/session.ts:steerInbox` вызывает `mutatePending` и лишь затем `execution.poke`;
`session/inbox.ts:publishMutation/projectDeliveryChanged` пропускает изменение
delivery только с противоположного значения, иначе возвращает LifecycleConflict.
Поэтому повторный PATCH steer→steer нельзя считать поддержанным пробуждением;
тождественность dev source установленному2.2.7 не доказана. Не ослаблять guard
на основании одного описания «Steering wakes session execution» и не менять fixture
на фиктивный успешный same-delivery PATCH. Альтернативный interrupt/resume способен
остановить конкурентно стартовавший agent и не входит в разрешение «без остановки».
После исследования пользователь адресно выбрал «Да, два адресных шага», затем
«Продолжай»: согласованы source-расширение, проверки, необходимое штатное обновление
host и применение только к указанному исходному input №22. Это не разрешение
пробуждать остальные задачи, повторять отменённую команду или применять interrupt.
Original receipts/history сохраняются. Операционный результат двухфазного пути
должен быть зафиксирован отдельно после его установки и реального вызова.

Source-проверка двухфазной версии:144 assertions PASS, включая actual migration с
сохранением всех колонок прежней Unknown receipt и SQLite-отказ на изменение
принятого step. Fixture native PATCH разрешает только противоположный delivery,
не имитирует успешный same-delivery wake. Два старых continuation-профиля сохранили
по294 PASS с прежним1.3.7 plugin. Original verify:
`f1c112c117c64cb6be11aa13dc20964b`; actual queued fixture evidence:
`artifacts/external-chat/queued-input-597dcc5f558144199e9f83cd05b66027`.
Public DTO/DevelopmentChat endpoint/UI не меняются: требуется host-only обновление,
не повторное обновление уже установленного пакета1.3.8.

## Реальная попытка №22 — остановлена до native mutation

Host source `61a2e99b4267c6b02b6465cf40bf17429d660814` установлен штатным update
`ef6827d59b0e4164bcc1d7190bfedbab`, child `3864948850874e42b3b8ee88ee53a958`:
Completed/0, оба lease Free; installed SessionManagement/ModuleContracts DLL совпали
со staging, API health ok, прежний DevelopmentChat1.3.8 сохранён.
После свежих owner/session/input/fingerprint проверок выполнен **один** wake POST
исходного `msg_2a802f408002JSL6nQlojiK5t0` с прежней revision. Результат18:39:53Z
по исходному журналу: `NotSent / PreSubmitUnconfirmed`. Native mutation не началась;
последующий pure GET подтвердил тот же receipt и неизменный исходный steer input.
Это не успешное пробуждение и не завершение №22. Команда проверки не повторялась.

Текущий общий код отказа не сохраняет конкретное неуспешное предусловие. Для
диагностики чтение `GET queued-inputs` дополнено owner-log `SessionManagement.InputWake`:
проверяются те же snapshot/Idle/clear input/workflow-idle условия без mutation или
создания intent; при отказе фиксируются только стабильный код и длительность,
не текст input. Чтение при busy workflow остаётся доступным. Исторический NotSent
этой диагностикой не переписывается; новая отправка после него не разрешена старым
согласием автоматически. На этом этапе адресный retry для known NotSent ещё отсутствовал.
Диагностический private прогон —147 assertions PASS, включая искусственно задержанное
чтение >5с, фиксированный `ObservationExpired` без input payload в логах, сохранение
журнала и доступность чтения при `WorkflowNotIdle`. Original verify
`e3866cc6e96f4d53bf3cd8e6b64f8c18`; это не повтор реального wake.

Диагностическая версия `236d6cf20057cc927ecb275b5c1362e98545a124` установлена:
update `3db15352d90049c0a7de7f42c4a8f0e7`, child
`4bd8673fb98d4c19abcaf68602e99b30`, Completed/0, lease Free, health ok.
Read-only проверка №22 в18:48Z завершилась за3.419с, вернула тот же Idle/single steer
snapshot/revision; отказов диагностического preflight в bounded host log не появилось.
До обновления чтение занимало6.083с вместе с подготовкой протокола; это гипотеза
о возможном истечении5с окна, **не доказанная причина** исторического отказа.
Текущая проверка не воспроизвела постоянную блокировку. Исторический точный код
потерян старым generic catch; новая диагностика не восстанавливает его задним числом.
Новых wake POST после исходного NotSent не выполнялось.

### Один адресный retry —1.3.9 и уточнение original NotSent steps

Пользователь явно выбрал «Да, добавить один повтор», затем адресно уточнил
«Да, учитывать NotSent steps». Согласован узкий операторский путь одного повторного
wake, если **parent и все original steps достоверны и NotSent**; отсутствие steps
также допустимо. Это owner-контракт, а не новый GUID для обхода:
исходная receipt остаётся неизменной/доступной по прежнему GET; отдельный дочерний
журнал ссылается на неё и адресное решение человека. Owner заново проверяет исходные
session/link/input/fingerprint, integrity parent/каждого step, Idle/clear/fresh snapshot;
Unknown, Submitting, Queued, иной владелец или частичный эффект не допускаются.
Сначала read-only подготовка, затем одна разрешённая новая попытка по supported API;
не расширять5с окно и не ослаблять проверки. Причина будущего отказа должна иметь
стабильный безопасный код/стадию. Это повтор **доставки уведомления**, не отменённой
команды; нового input/prompt, прямого native вызова или автоматического retry нет.
При необходимости обновляются только host и уже подключённый DevelopmentChat,
по штатным путям, без OpenCode/dispatcher/workers restart и push. Решение относится
только к исходному уведомлению №22; другим input/задачам права автоматически не даёт.

HTTP1.3.9 относительно `/external/links/{linkId}/queued-inputs/{inputId}/wake`:

- `GET /retry-check`: read-only `external-chat-input-wake-retry-v1`, ExpectedOriginal,
  ExpectedRevision, Ready/Code. Подготовка ≤25с без создания intent/native mutation;
  Ready — наблюдение, не разрешение/гарантия и не принимается от клиента обратно.
- `POST /retry`: strict JSON ≤2КиБ с `expectedOriginal`, `expectedRevision`,
  `approvalReference` (1–1024 символа). Это audit настоящего адресного решения,
  не аутентификация. Все условия проверяются снова у owner; body не содержит UUID,
  нового текста, payload, Ready/facts или списка шагов.
- `GET /retry`: pure оригинальные parent/child receipts (`original`, `attempt`),
  approvalReference; не native probe или возобновление работы.

Original NotSent/GET и original step-таблица не обновляются. Единственный дочерний
журнал `external_input_wake_retries` и его `external_input_wake_retry_steps` используют
тот же native SessionId/InputId как ключ, FK на parent, immutable human audit/binding
и отдельные step receipts; original steps проверяются bounded owner-чтением:
допустимы только достоверные immutable NotSent, включая нулевое количество.
Accepted/Submitting/Unknown/Queued, corrupt/противоречивые и over-budget steps
не считаются отсутствием native effects и не допускают child.
Unknown, Submitting, Queued, partial effects и наличие второго child запрещают новый
запуск. Дубликат с теми же условиями возвращает исходный child; другой approval или
binding не заменяет запись. Перед child intent — read-only подготовка, после него —
прежняя исполнительная pipeline со всеми повторными проверками/5с окном. Общая
верхняя граница ≤50с (≤25с подготовка + ≤25с выполнение), не расширение окна свежести.
Исход нового pre-submit отказа имеет стабильный безопасный Code: WorkflowNotIdle,
ExpectedSingleQueuedInputNotClear, ObservationExpired/Timeout, ReadQueueFull или
WakeProtocolNotSupported; неизвестная ошибка остаётся PreSubmitUnconfirmed.
При потере ответа — только GET `/retry`, не новый POST/UUID и не обход через parent
wake. Missing не считается успехом. Даже новый NotSent не разрешает второй child.

Source/private проверка child retry —204 assertions PASS; прежний установленный
DevelopmentChat1.3.8 с новым host — continuation2.2.7/public по294 PASS. Проверены
чистая подготовка, zero-step eligibility, CAS/изменённый input/истёкшее5с окно,
strict body/audit, concurrent unique child, полная неизменность старых колонок/GET,
SQLite immutable child, отказы для original step/Unknown/partial, child loss-of-ack
на каждом шаге и NotSent, общий alias fence, cold restart без повторов. Final verify
`8ea5fbe9fdfc4ea0b1339d0dc8c0fcc8`, queued evidence
`artifacts/external-chat/queued-input-4c0fd7f950ab4947ba70140724096956`.
Предыдущий compile failure CS9107 в новом exception исправлен стандартным
конструктором; не считается runtime прогоном. UI JS1.3.9 побайтно совпадает с1.3.8.

## Поставка1.3.9 и реальный отказ подготовки №22

Owner source `5b0df69fe9f6fab8489bc6457af2627140a0d686` локально в main. Host update
`1717887e5cc94a2e91ca738045da4b2d`/child `fa1b0136425948ba82123ed83435ab09` завершился
Completed/0, lease Free, health ok, installed DLL совпали со staging. Shell получил
cancelled при внешнем рестарте OpenCode, но исходные receipts подтвердили реальное
успешное завершение; обновление **не повторялось**.
Scoped DevelopmentChat1.3.8 →1.3.9 `0a93c17a-5eac-4d52-ad6e-96beadc76541` —
Succeeded/Completed/Running1.3.9; Status и catalog подтверждены, все20 managed файлов
совпали с проверенным новым пакетом. API health ok; UI не изменён. Агент OpenCode/
dispatcher/workers не перезапускал, original receipts/history не правил, push не делал.

При preflight установки обнаружена собственная ошибка запуска регрессии: в lifecycle
fixture передан original1.3.8 output вместо mutable копии, её manifest изменён до1.3.20.
Он сохранён как evidence, не использован как baseline.19 файлов остались прежними;
original manifest восстановлен в **отдельной** baseline-копии из неизменённого source
manifest1.3.9 обратным единственным изменением version, с проверкой JSON против Git
`cbe6e0a` и сохранением исходных checkout/patch EOL. Git-normalized LF-only кандидат
не совпал побайтно и был отклонён, не использовался. Все20 восстановленных файлов
побайтно совпали с installed1.3.8; installed bytes для построения не копировались.
Provenance: `artifacts/queued-input-1.3.8-baseline-restored-r2/restore-provenance.json`.
Public294 повторно PASS с точным1.3.8 на **другой mutable копии**, verify
`d016fd706bf34f3bb8d500b9d093f501`; чистая baseline осталась неизменной.

Реальный `GET wake/retry-check` №22 в20:00:51Z вернул
`Ready=false / OriginalHasNativeSteps`; child intent/POST не создавались. Pure original
GET по-прежнему NotSent/PreSubmitUnconfirmed с теми же ID/revision/observedAt. Успешный
NotSent GET проходит owner-проверку original steps: все имеющиеся записи достоверны
и имеют NotSent; Unknown/Accepted/Submitting или corrupt step дали бы Unknown.
Таким образом, есть учётная запись неотправленного шага, но условие согласованного
retry-контракта было строже — **ноль любых step-записей**. Не удалять/переписывать её
и не выдавать сохранённый NotSent за выполнение. №22 ещё не восстановлена.

Затем пользователь явно выбрал «Да, учитывать NotSent steps»: разрешено уточнение —
допустить ту же одну ещё не созданную попытку, если parent NotSent и
**все** original steps достоверны и immutable NotSent. Это не удаление step-записей,
не второй child и не расширение Unknown recovery. Изменения локализованы в owner
eligibility/общем fence и dedicated regression; API/DTO/DevelopmentChat1.3.9 не меняются.
На этом этапе source был обновлён; подтверждение последующей поставки и реальный
исход единственного child приведены ниже. Сам1.3.9 marker не доказывает версию owner.

Сохранённая прежняя формулировка минимального варианта: допустить один child при
parent NotSent и **всех** достоверных immutable steps NotSent, вместо требования
нулевого количества. Unknown/Submitting/Accepted/Queued/частичные эффекты и второй
child остаются запрещены; original journal/steps не меняются, все свежие guards и5с
окно сохраняются. После тестов — штатное host-only обновление и затем та же одна
ещё не созданная попытка, не дополнительный child.

Уточнение проверено:222 assertions PASS, включая child после integrity-checked
original NotSent step с полной неизменностью parent/steps и negative parent-NotSent
+ step Unknown/Submitting/Accepted/Queued/corrupt cases. Cold restart сохраняет обе
истории; общий fence блокирует Unknown child даже при original NotSent steps.
Существующий1.3.9 consumer — continuation2.2.7/public по294 PASS на отдельных mutable
копиях, original verify `472264a025dc46bb82d725652702e612`.
Evidence: `artifacts/external-chat/queued-input-4e76b678ab0048b4ace8bb08a6ef7e7f`.

## Поставка NotSent-step eligibility и исход единственного child №22

Source `485a190550d5a66aae06019a764e02d2e6c6cb1d` установлен штатным host-only update
`2c80cc74b1de44499c551d3d0eeb436b`, build child
`05f64d888f8f442f9a7c85a74c60585f`: Completed/0, оба lease Free. Installed
SessionManagement/ModuleContracts DLL совпали со staging
`a12cab378c254abb9aec73d7cf6f8b89`, API health ok. DevelopmentChat1.3.9 сохранён из
исходного scoped update `0a93c17a-5eac-4d52-ad6e-96beadc76541`; повторного plugin
update не было, API/DTO/UI не менялись.

После свежей успешной read-only подготовки выполнен **один** согласованный child
POST исходного input `msg_2a802f408002JSL6nQlojiK5t0`.
Child receipt: `NotSent / ObservationExpired`,
observedAt `2026-12-25T01:12:06.4888028+03:00` (24Dec22:12:06Z).
Original receipt сохранён: `NotSent / PreSubmitUnconfirmed`,
observedAt `2026-12-24T21:39:53.4327428+03:00`; ID/revision не изменились.
Child intent/result сохранены до/после POST в task-scoped внешнем каталоге:
`queue-correction-release/queued-input-22-wake-child-{intent,result}.json`.

Это достоверный отказ до native отправки, **не** успешное пробуждение и не выполнение
отменённой команды. Единственный child уже существует: повторный POST, другой UUID,
новый input/prompt, удаление journal или ручное переключение не являются продолжением
этого разрешения. Исходные parent/child/steps остаются неизменными. При уточнении
состояния — pure original GET `/wake` и `/wake/retry`.

Текущий диагностический вопрос: где именно истекают5с — внутри snapshot либо между
snapshot и последним pre-submit guard. Сохранённый Code различает истечение окна,
но не эти две стадии. В source установлен обязательный `UserChatContext.DemandAsync`:
он каждый раз читает полный `IGitWorktreeSummaryReader.ReadWorktreeAsync`, включая
branch inventory и `git status --untracked-files=all`, хотя использует только
Exists/Prunable/Accessible. Внутри первого5с окна — два вызова через ValidateSession
и ещё два в Deliver. Это кандидат на задержку, пока не ретроспективное измерение
исторического POST. Existing identity-reader не читает status/diff/fetch, но поддерживает
только linked worktree: основную копию нельзя молча лишить поддержки. Изменение общего
host admission и дальнейший recovery-контракт требуют отдельного адресного решения;
диагностический замер сам их не разрешает.

### Read-only замер общего admission — ITR-006

Protected verify `ca4c2eff598844d4a1208615cb1a9ba0`,25Dec01:21 local:
три последовательных вызова действующих readers на исходном worktree №22.
Полный summary:768/719/748мс; identity:403/355/426мс. Summary подтвердил
Exists=true/Prunable=false/Accessible=true, identity — Ready. В текущих условиях
четыре full-summary чтения занимают суммарно около2,98с, четыре identity — около1,58с.
Это измерение стоимости компонентов **сейчас**, не трасса исторического POST и
не гарантия, что замены достаточно для всего5с окна. Main-control identity вернул
Unavailable, подтвердив необходимость сохранить прежний путь основной копии.
Pure original/child GET повторно подтвердили соответственно
NotSent/PreSubmitUnconfirmed и NotSent/ObservationExpired; никаких POST не было.

Внешний воспроизводимый probe/evidence находятся в
`C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/queue-correction-release/`:
`admission-timing/AdmissionTiming.csproj`, `admission-timing-result.json`.
Probe вызывает существующие readers через AddGitWorkspaces, без нового Git-алгоритма,
зависимостей, кэша, записи в Git, доступа к native API/БД или обхода host permissions.

Предложенная граница следующего изменения, **до отдельного решения не реализована**:
владелец — общий host `UserChatContext`, не DevelopmentChat. Обязательную проверку
принадлежности/доступности нельзя перенести в optional-плагин. Использовать уже
существующий identity-reader для поддерживаемого linked worktree, сохранив прежний
summary-путь для основной копии и прежних допустимых случаев, которые identity-reader
не подтверждает. Не кэшировать готовый допуск, не убирать повторные проверки
ownership/disabled/Idle/questions/permissions, не менять5с окно. Затрагиваются все
потребители этого общего admission, поэтому нужны адресная host-регрессия, штатное
host-only обновление и read-only операционная проверка. UI/API/DevelopmentChat1.3.9,
parent/child/steps и лимит одного child остаются прежними. Новая доставка №22
не входит в это предложение: для неё пока нет согласованного owner-контракта.

### ITR-007 — согласованное ускорение host admission

Пользователь адресно выбрал «Да, ускорить host-проверку». Реализован минимальный
source-срез `UserChatContext.DemandAsync`: existing fresh identity-reader для linked
worktree; прежний summary-путь для main и случаев, где identity не подтверждает
адрес (включая ранее поддержанный unborn HEAD). Ready принимается только для того же
нормализованного directory. После **любого** пути остаются прежние проверки
доступности плагина и неизменности repository; нет кэша допуска. Не меняются SDK/DTO,
workflow/native guards, пятисекундный лимит, parent/child journals или число попыток.
Владелец — host: обязательную общую границу нельзя реализовать в optional-плагине;
DevelopmentChat1.3.9/API/UI не меняются, новые зависимости не добавляются.

Адресная регрессия — `tests/UserSessionCreationSmoke --admission`: настоящий
UserChatContext, scripted guards и private Git fixtures. Тест должен подтвердить
no-status/diff/fetch/branch-inventory trace для dirty linked, fresh повторные чтения,
сохранение main/detached/unborn, отказ на missing/prunable/foreign/replaced/nonroot,
изменение disabled/repository во время чтения, cancellation и сохранность user files,
index/config. Дополнительно — прежние wake222 и private HTTP/SQLite user-create.
Поставка и read-only операционный результат записываются после фактической проверки;
новая доставка №22 этим решением не разрешена.

Адресные проверки source выполнены:28 admission assertions PASS, включая настоящий
dirty/detached/unborn/main Git и защитные отказы;222 wake assertions PASS без изменения
лимита child/журналов. Original verify `6a39d4fb0afe4e13b9fb6381fa18c239`;
evidence `artifacts/user-chat-admission/238a3d75743a48999f73c9c30d6b730e` и
`artifacts/external-chat/queued-input-892cdd3ea38f47dcaace50e9f3f31572`.
Два первоначальных compile отказа нового теста (явная ссылка на existing GitWorkspaces
project и Span/await) исправлены, не считаются runtime PASS. Последующий private
user-create остановился до запуска host на отсутствующем wwwroot: fixture теперь
подключает static UI только в явно выбранном `--browser`, HTTP-only не требует UI
сборки. Это изменение test harness, не продукта или пользовательского UI.

Расширенный user-create suite **не прошёл**: при восстановлении private pending-create
после restart получил Waiting вместо Completed (`db6f213fbbb646b58e15f93eee74a27c`).
Контроль с прежним summary-only UserChatContext воспроизвёл тот же отказ
(`ef805e0250e2428f93ff325664d1bfda`, control также не PASS). Own fixtureDB сохранила
Error о недоступности плагина после restart. Связь со startup ordering owner worker /
isolated plugin требует отдельного исследования, не заявлена доказанной причиной.
Случай вне изменения linked admission: `BSR-bdd107f2877a418b241b07cdfb8abe56`.
Текущий patch не меняет этот lifecycle, не ослабляет assertion или disabled guard.

Before-install read-only проверка №22:4593/4995/5244мс на прежнем host. Snapshot
остался Idle/single steer с прежними ID/revision/fingerprint; оба parent/child receipt
неизменны, API health ok, DevelopmentChat1.3.9. Evidence внешнего runner:
`queue-correction-release/admission-installed-before.json`. Он запускался после
отрицательного baseline-control; wrapper сохранил exit1 этого control, хотя три GET
завершились успешно. Это свидетельство чтения, не успешный общий regression run.

Source host admission `068465d727d1b0f2d6d3230b9a633913e9d46075` установлен штатным
update `77134c3fca7c4fd599bde4a49e4bde99`, build child
`6ffcee1e8e9742919d0a5eb740245800`: Completed/0, оба lease Free. Установленные
TodoGraph.Module/GitWorkspaces/SessionManagement/ModuleContracts DLL совпали со staging
`56f052c03c0e4fd5859e2add811a960a`, API health ok. Existing DevelopmentChat1.3.9
с прежней глобальной isolated-привязкой сохранён, его повторного update не было.
Сохранён original proof `queue-correction-release/admission-fast-host-update-verified.json`;
итог read-only проверки после поставки фиксируется отдельно.

После установки —1804/1902/1767мс на тех же трёх GET №22 против4593/4995/5244мс
до обновления; среднее1,824с против4,944с. Snapshot во всех случаях Idle/single steer
с теми же original ID/revision/fingerprint. Parent **и** child GET до/после установки
полностью совпали, включая состояние/код/observedAt. API health ok,
DevelopmentChat1.3.9 не менялся. Read-only verify
`c79fd52c3b5f4645b81a839b28d25632` — Completed/0, lease Free; операция находится
в artifacts этой worktree, не в canonical main artifacts.
Evidence: внешние `admission-installed-after.json` и
`admission-fast-operational-verified.json`. Повторяемый GET-only runner
`verify-admission-installed.ps1 -Phase after` запускался через invoke-verify; он
сохраняет уникальный before/after output и отказывается перезаписывать существующий.

Измеренный read-only сценарий ускорен; это не подтверждение нового wake, выполнения
сессии или гарантии общего5с окна при любой нагрузке. Последнее согласие специально
исключало новую доставку: её не было. №22 всё ещё имеет original NotSent и единственный
child NotSent/ObservationExpired. Обе истории сохранены; действующий контракт второго
child не допускает. Для дальнейшего продолжения нужен отдельный адресно согласованный
owner recovery-путь, проверяющий **обе** прежние истории/все steps как достоверные
NotSent и сохраняющий их неизменными. Не подменять его новым UUID, old wake POST,
ручным PATCH или повтором отменённой команды. Эта запись — путь решения, не согласие
на реализацию или доставку. Ускорение общей host-проверки завершено в согласованных
границах; полный user-create restart suite остаётся известным отдельным NOT PASS.
