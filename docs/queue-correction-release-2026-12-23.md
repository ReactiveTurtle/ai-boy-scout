# Локальный релиз host и development-chat 1.3.5 — 23 декабря 2026

## Установлено и проверено

- Исходники host/Q3: `5a59765c20d890b0ad4991ac1ce037569649e56a`.
  Установленный AppHost сообщает informational version
  `1.0.0+5a59765c20d890b0ad4991ac1ce037569649e56a`.
- Штатный host-only update завершён. HTTP health — `ok`, страница — 200;
  хеши семи проверенных host/SDK/SessionManagement/UI-файлов совпадают со staging.
  Host stage не содержит `plugins`; версии и ownership всех плагинов после
  host-only update остались прежними, development-chat 1.3.4 был доступен как bridge.
- Только существующий global isolated-v1 `development-chat` обновлён
  с 1.3.4 до **1.3.5** штатным scoped updater. Отдельный original Status подтвердил
  **Succeeded / Completed / Running 1.3.5**. Плагин доступен и включён для проекта
  `58fdc758-a4ff-41f7-b9c0-dae4ed019fc1`; ошибок каталога нет.
- Соседние plugin ID/version/runtimeMode/ownership в публичном каталоге не изменились.
  Это сравнение каталога, не утверждение о неизменности всех mutable runtime-файлов.

## Оригинальные операции

SessionId всех собственных проверок/обновлений:
`ses_d682874b5ffeQA3waM0T5KIKz1`. CWD команд — `D:/Projects/boy-scout`.

| Операция | Исходный ID | Итог |
| --- | --- | --- |
| Подготовка полного UI/backend пакета | `c91b00800dcd441cb4536b7893d73d95` | Completed / 0 |
| Host deployment wrapper | `e2d0612d55b44c408fae1b50d9073545` | Completed / 0 |
| Вложенная host build/publication chain | `df0e5d17bc9d4ff1b49fa65c9af16b32` | Completed / 0 |
| Root restart admission | `ed99d601-b977-4865-86f5-bb244b01b90f` | RestartPrepared до штатного Stop |
| Scoped development-chat update | `97abecaa-aed6-4307-9f02-f040156df0ea` | Succeeded / Completed / Running 1.3.5; CLI 0 |
| Installed GET checks | `a1f2358756d34f8297f05a55e5ce82fa` | Completed / 0; ограничения ниже |

Root admission использовал текущие точные версии
`service-management-launch 2.0.2` и `development-chat 1.3.4`, без замены первого пакета.
Штатный updater держал Exclusive deployment → build/test leases, подготовил host при
работающем приложении и получил admission до Stop. Отдельных Stop/kill приложений или
worker-сессий не выполнялось. Legacy-задача TodoGraph.OpenCode отсутствовала;
native OpenCode не перезапускался. Host/пакет не публиковались вручную.

## Immutable пакеты

- Exact clean original 1.3.4:
  `D:/Projects/boy-scout/artifacts/opencode-chat-header-1.3.4-dc4184e-20261214-r1/development-chat`
  — managed digest `e7d43c94cd3fc56ec4abdf59fcaaf0d494f1ea307402a2ee553367f05e7fca46`.
  Его установка подтверждена прежним updater log операции
  `10eb6c5a-d02b-4a47-a91b-53a97b2199f2`; это не копия installed directory.
- Новый полный production-пакет 1.3.5, 20 файлов:
  `D:/Projects/boy-scout/artifacts/queue-correction-release-5a59765-20261223-r1/development-chat`
  — managed digest `d3830dfd93de3f6063db7a7711e463a04ea79eefda92ca4c7484f2e72285c4bb`.
  UI собран из текущего source штатным publisher, не взят из private placeholder.
- Manifest, кроме version, совпадает с original: API v1, isolated-v1,
  `DevelopmentChat.Plugin.dll`, export `development-chat-feature`, dependencies `[]`,
  `development.dialog` / `ui/main.js` / `tg-development-chat` / order 10.
  Assembly/SDK identity и net10 framework/deps сохранены; полные inventories сохранены.
  Оба external package digest повторно совпали после публикации.

## Installed read-only результат №24 и №16

Через публичный development-chat/SessionManagement API, последовательно и только GET:
health, общий/проектный каталог, protected link и WorkTurnFacts каждой ссылки — HTTP 200.

| Пожелание | Ссылка | Подтверждённый каталог |
| --- | --- | --- |
| 24 | `ae84a51a-a6e0-4840-8fbe-dd4177b931c2` | `D:\Projects\boy-scout-wish-000024` |
| 16 | `8b8997ad-c991-44a6-b4ee-7474c4a5ad07` | `D:\Projects\boy-scout-wish-000016` |

Link/project/session identity совпали с ожидаемыми. Для обеих ссылок возвращённый
Directory равен NativeDirectory и является точным Normalize fixed point. Это
согласуется с source-supported normalized-writer profile: AttachAsync сохраняет
Normalize(directory), ReadAsync возвращает Preview(stored Directory) с тем же Normalize.
Raw stored tuple старой произвольной привязки публичный DTO не раскрывает;
независимого чтения legacy DB/истории создания каждой ссылки не было. Не подменять
этим доказательство raw Directory произвольного legacy target и не нормализовать
или заменять NativeDirectory при построении чужого fingerprint.

**Admission последующих corrections не подтверждён:**

- Для обеих ссылок фактический NativeState — `Idle`.
- Questions и Permissions: `Observed`, `pending=false` на время чтения.
- QueuedInput: `NotSupported`, `ListContractNotSupported`, `pending=null`.
- Terminal: `NotSupported`, `TerminalContractNotSupported`, boundary IDs отсутствуют.
- Итог `complete=false`, общий pending `null`, code `WorkTurnIncomplete`.

Preview Idle не использован как доказательство готовности. HTTP 200 и успешная
установка означают доступность новых GET/DTO, а не полноту текущего источника.
Для следующего этапа нужны поддержанные источником queued-input/terminal observations
и все свежие machine guards; отсутствие возможности не разрешает fallback, новый
prompt, регистрацию intent или обход проверки. Этот релиз их не реализует.

Один заранее сохранённый собственный **noncommand** probe
`a80489f4-8247-4628-9de0-00f222c01991` проверил pure original receipt GET:
HTTP 200, контракт `external-chat-conditional-continuation-v1`, `Unknown`,
`OriginalReceiptUnknown`, `MayExecute=true`, ProofSource None. Submit не выполнялся;
отсутствие записи не трактуется как NotSent или разрешение retry. Legacy Check не вызывался.

## Границы и сохранность

Исторические 18 suites/G1 matrix не повторялись. Выполнены необходимые package/host
builds, штатные updates и текущие read-only operational checks. Полная UI-проверка
и native conditional submit/E2E, native CAS/Jobs/handles/SDK512 не выполнялись.
Исходный отказ от G1 bypass reproduction сохранён.

В рамках release-поручения canonical dispatcher Stop/Start, второй pool, реальные intents №24/16, prepare/delivery,
prompts/claims, permissions/AInbox, Recover/baseline registration, OpenCode restart/reload,
push/remote и изменения UI №24/28 не выполнялись. Installed source Q3 не доказывает,
что ранее запущенный dispatcher перечитал код; отдельный последующий этап описан ниже.
Все original receipts/logs/staging/backups сохранены; global queue byte invariance
не заявляется. Непроверенные OpenCode-клиенты не объявляются обновлёнными.

Evidence: `C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/queue-correction-release/`.
Полные exact commands/CWD/exits, inventories, original operation receipts, redacted
DTO observations и ограничения — в `report.md` этой папки.

Документ сверён с исходными receipts, updater Status и сохранёнными installed DTO.
Он фиксирует проверенную установку в указанном объёме, не готовность всей автономной
цепочки. Исходники релиза сохранены в `5a59765c`; публикация в remote не выполнялась.

## Последующий однократный handoff dispatcher

После сверки release evidence и локального коммита `d5525d9` выполнены ровно один
штатный `wish-pool-task.ps1 -Action Stop` и один `-Action Start` из основной копии.
Перед остановкой проверены точные action/WorkingDirectory задания Планировщика,
canonical Running/не paused, отсутствие correction-записей и пустые три слота.
Stop дождался освобождения singleton lease; перед Start canonical status подтвердил
паузу и отсутствие Running. Kill/остановки worker-сессий не выполнялись.

Операционная проверка `2026-12-23T10:35:15.3372758Z` подтвердила:

- новый единственный canonical процесс `75736` вместо `87840`;
- `processor.state=Running`, `paused=false`, свежий heartbeat `10:35:06.3731606Z`;
- `correctionSchedulingSource=wish-correction-dispatcher-source-v1`, issues пусты;
- ID/status/session/correction всех 37 записей совпали с pre-Stop snapshot,
  correction-записей по-прежнему нет, три слота пусты.

Это operational proof передачи singleton и загрузки Q3, не свежесть native facts,
не admission №24/16 и не побайтовое равенство mutable очереди. Неполные WorkTurnFacts
остаются блокером. Повторный Stop/Start, intents, prompts и OpenCode restart не выполнялись.
Исходный intent, terminal Stop/Start и before/after projections сохранены в
`C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/queue-correction-dispatcher-handoff/`.

## Последующий диагностический host-only выпуск

После нового адресного согласия «Да, диагностика» установлен host source `090e46d`,
без замены development-chat 1.3.5 и без повторного dispatcher Stop/Start. Уточнена
первая причина отказа №24/16: `InboxContract.Description` и
`TerminalContract.Description`. Совместимость остального native контракта не доказана,
допуск остаётся закрытым. Проверки, исходные операции и ограничения —
[WorkTurn contract diagnostics](workturn-contract-diagnostics.md#установленный-результат--23-декабря-2026-1420-utc).
