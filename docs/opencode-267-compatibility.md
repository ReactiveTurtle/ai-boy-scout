# OpenCode 2.6.7 — строгая совместимость SessionManagement

## Текущее подтверждение — ITR-COMPAT-005

Source/private verification: **9 suites / 1952 assertions PASS**:
compatibility267 219, compatibility227 60, G1 public/227/267 по294,
WorkTurn253, Pending216, inspection100, queued-input222.
Результаты: `artifacts/compatibility267-r1/results.json`, individual logs рядом;
подробные assertions/lifecycle evidence — `artifacts/external-chat/`.
Это собственные HTTP/SQLite/isolated fixtures, не фактическое продолжение №22.
Старый user-create restart suite в этот результат не входит.

Штатный preflight `update:todo-graph-plugin -Action Info` остановлен **до Info**
при запросе Windows elevation: `Start-Process -Verb RunAs` вернул
`The operation was canceled by the user`, exit1. Установки/остановки API ещё нет.
Действующий host остаётся `1.0.0+1db31666dfe06e1316e8c6a942a9cc15e4f1dacf`,
DevelopmentChat1.3.10, health ok. Подтверждение UAC требуется от человека;
нет повторного запроса автоматически, прямой замены DLL или обхода установщика.
До успешного host update и actual GET22 установленная совместимость не заявляется.

## Область

По адресному ответу «Да, исправить блокер» исправляется первый блокер №22:
существующий адаптер SessionManagement, private-проверки, штатное обновление host
с кратким перезапуском только API TodoGraph, затем read-only сверка исходного ввода
и двух старых wake receipts. Новая доставка, повтор команды, второй child retry,
изменение владельца/статуса №22, перезапуск OpenCode/dispatcher/workers не разрешены.

Владелец — встроенный provider adapter SessionManagement: отдельный плагин дублировал
бы transport/ownership/read-budget. Публичный API/права/consumer не меняются.
Нового экрана нет; пользовательский результат — достоверное чтение состояния через
прежний owner API вместо `TerminalContract.Parameters`/HTTP503.
Для фиксированного JSON-сравнения достаточно существующего System.Text.Json;
новая библиотека и универсальная нормализация схем не нужны.

## Подтверждённое отличие

Bounded owner `GET .../workturn-contract` для существующей ссылки №22:
sourceVersion **2.6.7**, coverage Complete, **135** сравнений, одно несовпадение:
`/api/session/{sessionID}/message/get/parameters`.
NodeDetails Complete/AnnotationsOnly, **0** omitted fields.
У `limit/order/cursor/type` те же четыре description перемещены из parameter в
его `schema`. Остальные значения, required, enum, descriptions операций,
20 identity/49 terminal definitions, prompt и receipt contract не менялись.

Новый compile-time `OpenCode267` доступен только при точной transport version
`2.6.7`. Выбор требует согласованного полного набора восьми tracked roots:
новые parameters и остальные public roots. Прежний полный public snapshot также
допускается. Смесь public/227/267, неизвестное описание, дополнительное поле,
изменённый enum/required дают отказ, не fallback/learning. Остальные строгие
schema/body/identity/pending/latest-prefix checks остаются обязательными.
267 использует public body allowlists; отсутствующие поля 227 не наследуются.
G1 и queued-input prepared plans сохраняют тот же schema/version/connection.
Inspector остаётся диагностикой относительно public snapshot, не admission.

## Воспроизводимая проверка

`--compatibility-267`: independent official public document + сохранённый bounded
owner report; ephemeral owned HTTP, никаких native пользовательских вызовов.
Проверяются positive read/G1/queued-input, отсутствие мутаций, mixed/unknown-version/
annotation/type/enum/required/49-reference/identity denials, строгие bodies,
partial response и before/after stability, public fallback целиком.
До patch положительный кейс воспроизвёл отказ; после patch — PASS.
`--continuation-267 <private-packages>` повторяет прежний G1 suite; POST только
моделируется собственным fixture, никогда не отправляется в настоящую сессию.

Pinned независимые данные:

| Fixture | SHA256 |
| --- | --- |
| Исходный public документ (сохранённый прежними suites) | `458DA206A07101287C03E91483975BE77EC89A9E9F94634D89A7921EED5D1C04` |
| Дополнительный официальный public документ, `https://opencode.ai/docs/openapi.json` | `49F93571EB6BB5E4974926A0F9B25DA4C1150D37C61C6BBD03A820409ABCC7B6` |
| Сохранённый owner report 267 | `D26ED74A216CE4F0EEC786E88DDE11837CE854F63AFC0D7C975F7AB83A5E9A93` |
| Сохранённый owner report 227 | `8F3DEC81C62B13716F8DD773C15EEEC84A8AB51F868FEDC951D46C18976F04EB` |

Прежний временный полный public файл недоступен. Второй официальный документ
независимо сравнён с обоими committed golden snapshots: все 20/49 definitions и
message GET совпадают. Старый hash не удалён, golden snapshots не переписывались.
Это новый test input, не восстановление старых raw-evidence и не разрешение live
schema использовать как expected в production.

Общая защищённая цепочка:

```powershell
& ./scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command '& ./tests/ExternalChatSessionsSmoke/verify-compatibility267.ps1 -PublicFixture "<saved-public.json>" -Metadata227 "<saved-227.json>" -Metadata267 "<saved-267.json>" -UiPackagePath "<immutable-external-development-chat>" -Output artifacts/compatibility267-r1'
```

Скрипт собирает private API package, берёт неизменённые UI assets только как manifest
placeholder и копирует пакет отдельно для каждого lifecycle suite. Ничего не
устанавливает. Выполняются обе compatibility matrices, G1 public/227/267, WorkTurn,
Pending, inspector и queued-input regression. UI не меняется и не проверяется.
Фактические результаты установки и read-only №22 фиксируются отдельно после
штатного host update; fixture PASS не означает, что №22 продолжила выполнение.
