# Адресное продолжение ожидающего ввода

Статус: source, ещё не установлен и не применён к №22. Владелец — SessionManagement;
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
элемент `delivery=queue`. Compaction/move, несколько inputs, steer, изменившийся
payload/граница, Unknown/NotSupported и недоступный источник отклоняются. Общий
finite command limiter, SessionCommandGate, bounded reads и 5-секундное окно
свежести переиспользуются; отдельного неограниченного worker нет.

Owner проверяет fixed публичный/2.2.7 native профиль, включая фактический inbox PATCH,
не выбирает маршрут по догадке. Единственная mutation —
`PATCH /api/session/{originalSession}/inbox/{originalInput}` с `delivery=steer`.
Нового сообщения/UUID/текста/permission reply нет. Native API не предоставляет CAS
session lease: короткое окно повторной проверки не объявляется атомарной блокировкой
других клиентов. Это операторское действие, не автоматический допуск всех pending.

## Исход операции

Отдельная таблица SessionManagement `external_input_wakes` хранит один неизменяемый
адрес на пару **original native SessionId/InputId**, в том числе через aliases.
Исторические sends/continuations/сообщения не переписываются. Recorded фиксируется
до проверки/отправки; Submitting — до единственного PATCH. Native 204 даёт Accepted,
но **не** доказательство выполнения или завершения задачи.

Ошибка до отправки — NotSent; после возможного PATCH — Unknown. Повтор POST возвращает
исходный receipt даже после Recorded, NotSent, Unknown или restart, не повторяет PATCH.
Другой revision/alias не создаёт новую попытку. При потере ответа — original GET,
не новый UUID/новое сообщение. Missing receipt/отсутствие input не доказывают успеха.
Recorded/Submitting/Unknown удерживают общий fence нового ввода и adoption до
поддержанного отдельного решения; автоматический retry/recovery здесь не реализован.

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
