# OpenCode 2.6.7 — строгая совместимость SessionManagement

## Текущее подтверждение — ITR-COMPAT-005

Source/private verification: **9 suites / 1952 assertions PASS**:
compatibility267 219, compatibility227 60, G1 public/227/267 по294,
WorkTurn253, Pending216, inspection100, queued-input222.
Результаты: `artifacts/compatibility267-r1/results.json`, individual logs рядом;
подробные assertions/lifecycle evidence — `artifacts/external-chat/`.
Это собственные HTTP/SQLite/isolated fixtures, не фактическое продолжение №22.
Старый user-create restart suite в этот результат не входит.

Первый штатный Info остановлен до исполнения при отменённом Windows UAC, exit1.
После нового адресного ответа **«Повторить, подтвержу UAC»** повторный Info успешен,
выполнены локальная FF-интеграция и ровно один штатный host-only update.
Рестарт OpenCode прервал первый вопрос, не дал согласия: собственный form GET
подтвердил отсутствие ожидающего вопроса перед повторной доставкой вопроса.
Отказ UAC не обходился; прямой замены DLL/повтора Unknown не было.

## Установленный результат — 29Dec2026 UTC

Host **`1.0.0+5a35ffa80695176cf0a71b90c2d7f9d5c115d84b`**, прежний baseline1db3166.
Host production-исходники между baseline и прежней mainead6d88 не отличались;
единственное поведенческое изменение этой поставки — `NativeContractProfiles.cs`.
Пять файлов установленного host/SDK/SessionManagement/UI совпали со staging.
Health ok, API/UI готовы; каталог версий/ownership плагинов не изменился,
DevelopmentChat **1.3.10** по-прежнему enabled/available в исходном проекте.
Пакеты плагинов не заменялись. Перезапущен только API TodoGraph, не OpenCode,
dispatcher или исполнители. UI не менялся, браузерный сценарий не заявляется.

| Операция | Исходный ID | Подтверждение |
| --- | --- | --- |
| Полная private-проверка | `1cb8644087654a41bd94b21962b6d2d6` | Completed/0, 9 suites/1952 assertions |
| Штатный host update | `a7247f720a644edfa85af6a2698dab36` | Completed/0 |
| Вложенная сборка/публикация | `db2fe45e6b6d4adf977c2f138f57afd9` | Completed/0 |
| Exact restart admission | `2fbe9473-df17-442c-96a3-7d2677e5818a` | RestartPrepared **до Stop**, не итоговая квитанция выполнения №22 |
| Installed GET-only check | `148ce1484ba14b0ca57d403f179a4844` | Completed/0, девять HTTP200 |

Actual owner GET исходной ссылки №22 подтвердил:

- WorkTurn **Complete=true / Terminal=Observed**, вместо TerminalContract.Parameters.
- `queued-inputs` **HTTP200**, один прежний synthetic
  `msg_2a802f408002JSL6nQlojiK5t0`, `delivery=steer`.
- Original revision `B80C20A2E5EE11123ECB5A00EE2050D7B659DD8968CB1196EF3C546A8CB4C879`
  не изменилась; identity/link/directory и №22 active/pool-2/original session сохранены.
- Обе полные старые квитанции совпали с pre-update snapshot:
  original **NotSent/PreSubmitUnconfirmed**, единственный child **NotSent/ObservationExpired**.
- Read-only `wake/retry-check`: **Ready=false / ChildAlreadyExists**.

**Совместимость восстановлена, №22 ещё не запущена.** Новых сообщений, wake/PATCH,
повтора исходной команды и нового child не было. Acceptance/Ready не приписываются.
Текущий owner API не допускает следующую доставку после существующего child.

Следующее предложение, **не реализовано и не разрешено текущим исправлением**:
отдельно спроектировать адресный owner recovery для исчерпанной достоверной NotSent
попытки. Минимальная граница — SessionManagement, неизменные original/child/steps,
свежая проверка той же identity/input/revision и отсутствия возможной доставки,
явная отдельная квитанция нового решения, отказ при Unknown/Submitted/изменениях.
Нельзя обойти лимит новым input/UUID/alias или переименовать второй retry в
«восстановление». Дизайн, реализация контракта, установка и реальная новая доставка —
разные границы согласования; до их подтверждения только чтение.

Полные snapshots/commands/receipts/checker:
`C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/queue-correction-release/opencode267-*`.
Повторить только безопасную установленную проверку:

```powershell
& ./scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command '& C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/queue-correction-release/opencode267-check-installed.ps1'
```

Не повторять `opencode267-update-host-once.ps1`: он хранит исходный intent и
отказывается создавать вторую установку. При неизвестном ответе читать исходные
Status/receipts. Финальные documentation-only изменения не требуют повторной установки.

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
Фактические результаты установки и read-only №22 приведены выше; fixture PASS
не означает, что №22 продолжила выполнение.
