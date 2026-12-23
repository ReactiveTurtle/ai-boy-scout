# Fixed OpenCode2.2.7 compatibility — ITR-COMPAT-004

## Scope and status

По новому адресному выбору «Да, source-only» добавлен отдельный фиксированный вариант
наблюдённого2.2.7 для Pending/WorkTurn и G1 preparation. Затем по отдельному решению
«Ревью и установка», после whole14 PASS, установлен host source1f4cfe6 и проверены
GET №24/16: Complete=true, pending=false, terminal Observed у обеих ссылок.
Это **не разрешение реального POST/продолжения №24/16**. DC1.3.7 не заменялся.
Операционные доказательства — [release](opencode-227-compatibility-release-2026-12-23.md).
Владелец — SessionManagement; default public SDK/GET/consumer/plugin1.3.7 без изменений.
Новый плагин или raw-native путь дублировал бы transport/ownership/read-budget владельца.
UI отсутствует: это внутренний compatibility adapter, не новый пользовательский экран.

Основание — [разрешённый installed metadata report](workturn-contract-node-details-release-2026-12-23.md):
135comparisons,8известных отличий,6detailsComplete/0omissions, одинаковых для обеих ссылок.
Actual metadata — данные для отдельного решения, не автоматически доверенный профиль.

## Finite source profiles

`NativeContractProfiles` хранит два compile-time snapshot: прежний fixed public и
ровно известные2.2.7 отличия. Новый snapshot строится **только** из fixed public constants
с фиксированными literal-трансформациями; provider schema/report не служит expected.
Нет общей нормализации/удаления annotations, wildcards optional fields, registry learning
или schema/ref resolver. Оставшиеся20identity/49terminal definitions и контракты списков,
prompt/response/original receipt по-прежнему проверяются прежними строгими predicates.

Новый вариант доступен только при `connection.Version == "2.2.7"` из подтверждённого
owner transport. Для этой версии все8изменённых корней обязаны совпасть **с одним**
из fixed snapshots. Смешанный/неизвестный набор даёт Unknown variant: inbox pending=null,
terminal NotSupported, G1 preparation отказ **до** отправки. Само совпадение8корней
не заменяет полную оставшуюся проверку схемы/тела. Для прежних source versions остаётся
старый public path, всё ещё требующий исходного точного profile. Неподтверждённый2.2.7
snapshot под другой version не распознаётся; версии/допуски не приходят от клиента.

Точные отличия:

- два literal operation descriptions inbox/message;
- четыре parameter descriptions перемещены внутрь `schema` без изменения типов/required;
- AgentAttachment без description, prompt.id/metadata/resume без descriptions;
- нет optional Assistant.credentialID/time.firstToken, Compaction.Completed.credentialID,
  ToolState.Running.data. Никакие дополнительные удаления не разрешены.

Read version/variant проходит последовательно через owner adapter → Pending/WorkTurn →
G1 prepared plan; final WorkTurn использует тот же schema/variant/connection. Нового
GET между последней проверкой и FIRST POST нет. Prepared receipt reader/POST codec/
owner journal/CAS/FIRST-only/Unknown/original-ID правила не менялись.

Body227 также не разрешает отсутствующие в его schema Assistant credentialID/firstToken
и Running.data. Public body allowlists сохранены. Latest idle+assistant/created/completed/
finish/успешный outcome/finished tools и before-after stability остаются обязательными.
Наличие running tool, failure/interruption/retry/error или неполнота не становятся Ready.
Нет более мягкого fallback на old public после отказа нового/mixed227 snapshot.

Диагностический135-comparison inspector по-прежнему сравнивает с public expected и
может показывать8mismatches даже при распознанном227 variant. Inspector не authority.
Missing id/resume descriptions не доказывают native CAS/idempotence/consent. Реальное
продолжение требует отдельно подтверждённых полных owner/queue/operation/slot guards.

## Private verification (no installed/native-user calls)

`--compatibility-227`: собственный ephemeral loopback HTTP через actual adapter,
exact positive fixture,8mixed-root denials, extra-field/description/unknown-version/
reference/identity denials, строгие body/pending/partial-prefix cases, old public
compatibility. G1 prepare/identity/final read/original receipt — только GET, никаких POST.

`--continuation-227 <private-packages>` повторяет существующий G1 fixture с наблюдённым
schema и transport version2.2.7; прежний selector сохраняет public fixture. Inert native
POST/ack моделируются **только в собственном fixture**, не в OpenCode/пользовательской
сессии. Прежние asserts/journal/Unknown/pure-originalGET/drain/6collections сохраняются.

Независимый test oracle: pinned публичный документ (SHA256458DA206...D1C04) плюс
`OPENCODE_227_METADATA_FIXTURE` — saved observed owner report
SHA2568F3DEC81C62B13716F8DD773C15EEEC84A8AB51F868FEDC951D46C18976F04EB.
Fixture loader проверяет hash,6complete/0omissions и соответствие expected исходному
public fixture, затем копирует только actual6+2descriptions. Production constants не
читаются тестовым oracle, live URL/registration/provider DB fallback отсутствует.

Полная protected цепочка включает оба G1 profiles, WorkTurn/Pending, inspection и
фактическую передачу инструкций initial/continue/recovery. Все builds/tests только
invoke-verify с собственным SessionId; lifecycle использует разные новые private outputs.
Существующий immutable production1.3.7 копируется, никогда не мутируется тестом.
Сборка или fixture PASS не являются installed/native operational verification.
