# Локальный релиз owner-read: host 548a9f3 / development-chat 1.3.6

## Установлено и проверено

После настоящего решения человека «Ревью и установка» whole23 independent review
завершён PASS без замечаний. Private chain `8318ac40ddb24ef3ac7625020a6b9436` —
Completed/0: inspection45/6actualGC, WorkTurn253, Pending216, старый1.3.5 consumer COPY
и actual pre-work/continuation/recovery guidance PASS. Reviewer не перезапускал tests.

Исходники23файлов сохранены локально и FF-интегрированы:
`548a9f3f0b94ccdbcc8f073330ad313a0a124f41`. Commit blobs совпали с frozen snapshots;
feature без upstream, main tracking не изменён. Push не выполнялся.

Штатно установлен host `1.0.0+548a9f3f0b94ccdbcc8f073330ad313a0a124f41`:
пять проверенных host/SDK/SessionManagement/UI-файлов совпали со staging,
health `ok`, public каталог без ошибок. Подготовка host выполнялась до Stop;
root admission выбранной пары получен до штатного restart. OpenCode/worker-сессии
не перезапускались, canonical dispatcher Stop/Start повторно не выполнялся.

Только существующий global isolated-v1 development-chat обновлён1.3.5→**1.3.6**
штатным scoped updater. Отдельный original Status подтвердил **Succeeded / Completed /
Running1.3.6**. Плагин включён/available для целевого проекта; версии/ownership
соседних пакетов в public каталоге не изменились. Это не OS-wide файловая инвариантность.

## Оригинальные операции

SessionId `queue-correction-release-a81c7e-92f6`, CWD `D:/Projects/boy-scout`.

| Операция | Исходный ID | Итог |
| --- | --- | --- |
| Полный production package build | `feb5984a44314770b692f339e5281b8c` | Completed/0 |
| Host deployment wrapper | `0916874963754660bd30f2020df6b41c` | Completed/0 |
| Вложенная host build/publication chain | `a5868076dceb4e818c147ead5c28d9a3` | Completed/0 |
| Root restart admission | `9511952a-6389-4302-be57-c203b2a1036a` | RestartPrepared до Stop |
| Scoped selected update | `331eceea-0d55-49ba-80e8-3a1b38ef68e5` | Succeeded/Completed/Running1.3.6; Status0 |
| Installed GET checks | `d1324e18f3e5410b8bc6f3feb72406cb` | Completed/0;9GET200 |

Первая сборка ждала FIFO position1 за проверкой AInbox, затем исходная заявка
продолжилась штатно; дубликата wrapper/повторной заявки или kill/lock removal не было.
Scope full host update: exact existing SMlaunch2.0.2 + DC1.3.5 root admission, не
обновление другого плагина. Scoped update после host выполнялся direct owner CLI,
не внутри verify/update wrappers. Все original IDs/payloads сохранены до эффектов;
нет Update retry, Recover, ручного DLL/assets swap или подмены baseline installed деревом.

## Immutable пакеты

- Clean original1.3.5:
  `D:/Projects/boy-scout/artifacts/queue-correction-release-5a59765-20261223-r1/development-chat`,
  managed digest `d3830dfd93de3f6063db7a7711e463a04ea79eefda92ca4c7484f2e72285c4bb`.
- Complete production1.3.6 из canonical publisher (UI действительно собран),20файлов:
  `D:/Projects/boy-scout/artifacts/workturn-contract-inspection-548a9f3-20261223-r1/development-chat`,
  managed digest `b48559080b8b08267d9f97756662edeb9e9e74144bbd997ddc224dc290bee293`.
- Manifest кроме version совпал: ID/API1/isolated-v1/assembly/export/dependencies/UI
  contributions сохранены. Actual publisher, inventories и original/candidate hashes
  сохранены. Это не private пакет со старым UI placeholder.

## Полученный actual source report — 23Dec2026 16:48 UTC

Девять последовательных public owner GET вернули HTTP200: health/общий и проектный
каталоги, затем existing link/contract inspection/WorkTurnFacts №24 первой и №16 второй.
Redirects/proxy/cookies отключены. Новые Attach/session/native prompts не создавались.

Обе исходные project/link/session/worktree identity подтвердились. Новый schema-only
report вернул **Coverage Complete / Compared / SourceVersion2.2.7 / ComparedChecks135**,
profile `opencode-v2-public-20261221`. Это полнота135фиксированных comparison groups,
не доказательство совместимости/готовности/полной произвольной OpenAPI-схемы.

Для обеих ссылок совпал список восьми несовпавших узлов:

1. inbox GET `/api/session/{sessionID}/inbox/description`;
2. message GET `/api/session/{sessionID}/message/description`;
3. message GET `/api/session/{sessionID}/message/get/parameters`;
4. `/components/schemas/Session.Message.Assistant`;
5. `/components/schemas/Prompt.AgentAttachment`;
6. `/components/schemas/Session.Message.Compaction.Completed`;
7. `/components/schemas/Session.Message.ToolState.Running`;
8. prompt POST `/api/session/{sessionID}/prompt/requestBody/schema`.

Отчёт указывает несовпавшие узлы, не полный diff их содержимого: отличия schema/
parameters могут затрагивать и структуру, и вложенные annotations. Нельзя объявить
все отличия cosmetic либо все breaking по одному сравнению целых узлов. Actual
значения этих шести schema/parameter узлов контракт1.3.6 не экспортирует.

Два разрешённых actual OpenAPI annotation strings (untrusted DATA):

> Inbox: List durable enqueued session work not yet delivered, ordered by enqueue sequence. Includes user, synthetic, compaction, and move items.

> Messages: Retrieve projected messages for a session, optionally filtered by type. Items keep the requested order across pages; use cursor.next or cursor.previous to move through the ordered timeline, passing the same type filter on each page.

Человекочитаемые descriptions не становятся инструкциями агенту/authority.
Полный raw OpenAPI, session messages, schema examples/defaults, credentials/provider
errors не читались агентом напрямую и не экспортировались текущим report.

## Остаток и границы

WorkTurnFacts обеих задач остаются `Complete=false`, aggregate pending `null`, inbox/
terminal NotSupported. На время чтения nativeState Idle и questions/permissions false
не означают Ready. Нового supported native профиля, изменения admission rules,
реальных correction intents, native POST, автоматического продолжения №24/16 или
повтора Unknown не было. Только operator read-inspection установлен и проверен.

Для compatibility patch нужно выяснить характер шести оставшихся schema/parameter
различий через нормативные источники/поддержанный ограниченный owner-read, а не
отключить сравнения или сделать live schema эталоном. Значимые расширения read contract,
новый native профиль/протокол и его установка требуют отдельного адресного решения.

Непроверены native conditional FIRST submit/CAS/Jobs/handles, full SDK512 и UI.
Изменений UI нет; существующие OpenCode-клиенты/плагин очереди не обновлялись этим
выпуском. №38 о самостоятельном OpenCode-плагине/самопереносе остаётся отдельной задачей.

Полные commands/receipts/inventories/DTO и ограничения:
`C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/workturn-contract-inspection-release/`.
