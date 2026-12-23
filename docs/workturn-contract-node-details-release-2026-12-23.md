# Локальный релиз NodeDetails: host5d2005f / development-chat1.3.7

## Результат и разрешение

Человек отдельно выбрал «Ревью и установка»: whole12 independent review → при PASS
локальное сохранение/FF → production1.3.7 → штатный host update и только выбранный
development-chat1.3.6→1.3.7 → GET №24 первой, №16 второй. Вся цепочка выполнена.
Reviewer — PASS без замечаний; независимый rerun/hash recomputation не выполнялся.

Установлен host `1.0.0+5d2005fb95ed213c1e04b52c786e2674417f447b`, selected global
isolated-v1 development-chat **1.3.7**, original Status **Succeeded/Completed/Running**.
Пять host/SDK/SessionManagement/UI-файлов совпали со staging, health ok, target project
enabled/available, версии/ownership соседних пакетов в public каталоге не изменились.
Плагин/UI OpenCode этим выпуском не обновлялись. UI-код TodoGraph не менялся.

Source12files сохранены локально и FF-интегрированы:
`5d2005fb95ed213c1e04b52c786e2674417f447b`, parent2653cda. Все Git blobs совпали с
проверенными frozen snapshots после штатного EOL-normalization. Feature без upstream;
main tracking не изменён. Всё сохранено локально, не опубликовано; push запрещён.

## Исходные операции

SessionId `ses_d7699eeb4ffebNKe1NGMefsJPs`, CWD canonical `D:/Projects/boy-scout`.

| Операция | Исходный ID | Итог |
| --- | --- | --- |
| Private regression | `4f006620e9b64aaa8f2cc806beff46db` | Completed/0; inspection100/6GC, WorkTurn254, Pending216, oldconsumer6, actual guidance PASS |
| Production build | `9c0333a0382c42d7b0ed3ed4a9cf5687` | Completed/0,20production files |
| Host deployment | `f5580812327f48b49dc3c9984596c675` | Completed/0 |
| Nested host build/publication | `585811481087439da63fe564008a9edb` | Completed/0 |
| Exact root admission | `c281bba0-e44a-4fea-a16f-03e13fb62f59` | RestartPrepared до Stop |
| Scoped selected update | `8f0d8943-c573-44d5-82ce-e1d0f7013e7b` | Succeeded/Completed/Running1.3.7, отдельный original Status0 |
| Installed checks | `5b2a9118764b47c4b0c88fecc26a0c14` | Completed/0,9serialGET200 |

Host staging `artifacts/todograph-host-prepared/bbc493563b5c43c08f596206cc18cd98`
подготовлен до Stop. Selected root pair SMlaunch2.0.2+DC1.3.6 подтвердил admission;
live handles не завершались. Scoped update после host выполнялся direct supported CLI,
не nested wrapper/manual DLL swap. Original UUID сохранён до Update и не заменялся.
OpenCode/dispatcher/worker-сессии не останавливались. Recovery/повторов Unknown не было.

## Неизменяемые пакеты

- Clean original1.3.6: `artifacts/workturn-contract-inspection-548a9f3-20261223-r1/development-chat`,
  managed digest `b48559080b8b08267d9f97756662edeb9e9e74144bbd997ddc224dc290bee293`.
- Complete production1.3.7: `artifacts/workturn-contract-node-details-5d2005f-20261223-r1/development-chat`,
  managed digest `fd0b58d41842a3919e419769aab846079bfea028509eb247c8294940f008da5c`.

Manifest кроме version совпал, UI действительно собран publisher, все20файлов
инвентаризированы. Original/candidate fingerprints после установки не изменились.
Private lifecycle менял только свои новые outputs, никогда original/production package.

## Фактические данные —23Dec2026 17:44UTC

Проверены9public owner GET: health, global/project catalogs, затем existing link /
inspection / WorkTurnFacts №24 и №16. Identity исходных ссылок/сессий/worktree сохранена.
Redirects/proxy/cookies отключены, parallelism1, никаких Attach/POST/native fallback.

У обеих ссылок одинаковый Profile (JSON deep equality независимо от времени envelope):
SourceVersion2.2.7,135comparisons,8mismatches; основной Coverage=Complete и отдельный
NodeDetails.Coverage=Complete, все6узлов с0omissions. Это metadata coverage, не Ready.

| Несовпавший узел | Подтверждённое отличие actual2.2.7 от fixed public snapshot |
| --- | --- |
| inbox GET description | Иной текст про durable enqueued work/enqueue sequence |
| message GET description | Иной текст про projected messages/сохранение order across pages |
| message GET parameters | Те же name/in/schema/required; descriptions перемещены с parameter на вложенный schema |
| Prompt.AgentAttachment | Отсутствует description; структурные поля совпадают |
| prompt request schema | Отсутствуют descriptions у id,metadata,resume; структурные поля совпадают |
| Session.Message.Assistant | Отсутствуют optional `properties.credentialID` и `properties.time.properties.firstToken` |
| Session.Message.Compaction.Completed | Отсутствует optional `properties.credentialID` |
| Session.Message.ToolState.Running | Отсутствует optional `properties.data` |

Последние3узла действительно структурно отличаются;4отсутствующих поля не входят в
required. Для остальных трёх детализированных узлов label AnnotationsOnly означает
равенство после удаления **только** title/description annotations. Это ограниченное
сравнение, не общая семантическая эквивалентность произвольных JSON Schema.

Статическое чтение существующего reader подтвердило: Assistant credentialID/firstToken
и Running.data уже optional в body checks; completed/created/finish, успешная latest
idle boundary и завершённые tools по-прежнему обязательны для наблюдаемого успеха.
Это помогает ограничить будущий compatibility patch, но не заменяет его fixture/runtime
проверку и не означает, что нынешний reader допущен к actual2.2.7.

## Что не изменилось

WorkTurnFacts обеих задач **Complete=false**, inbox/terminal NotSupported, pending=null.
Все NativePending/WorkTurn/G1 Supported/Prepare и owner admission файлы остались
неизменными в этом diagnostic patch. Ни details label, ни idle/нет pending questions
не разрешают продолжение. Correction intents/prompts/реальных submit не было.
Исторические Unknown commands/receipts/resolutions не переписывались и не повторялись.

## Следующий отдельный шаг

Предложение, **не реализовано**: finite explicit compatibility profile для наблюдённого
2.2.7 с exact ожидаемыми отличиями, сохранением прежнего public profile и строгих
identity/pending/latest-boundary/prompt/receipt проверок. Не runtime learning, не
глобальное игнорирование descriptions/optional fields и не generic schema resolver.
Reader и G1 profile predicates должны согласованно распознавать известный вариант;
semantic claims prompt.id/resume не выводятся из отсутствующих descriptions.

До изменения Supported нужен новый адресный выбор. Сначала source/private checks:
положительный exact2.2.7 fixture, отрицательные unknown/mixed/extra-removal cases,
сохранение прежнего public profile, WorkTurn и G1 FIRST/pure-receipt regressions без
реального POST. Установка профиля и actual GET/fresh guards — следующий отдельный этап.
Реальное продолжение24затем16, slots/operation resolutions/ownership/permissions/Unknown
требуют самостоятельного подтверждения прежних полных guards и действующей области.

Полные commands/receipts/DTO/inventories/postchecks:
`C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/workturn-contract-node-details-release/`.
№38/29runtime/36production/AInbox implementation этим выпуском не затрагивались.
