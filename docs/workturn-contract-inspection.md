# WorkTurn contract inspection — development-chat 1.3.6

## Статус и согласованная область

Первоначальный этап «Owner-read: source» разрешал только новый ограниченный
read-only контракт и private-проверки, без установки/runtime. Затем человек отдельно
выбрал «Ревью и установка»: после whole23 PASS установлен host source `548a9f3` и
development-chat 1.3.6, выполнены разрешённые public GET №24/16. Никаких OpenCode/
dispatcher restart, intents/prompts или изменения supported profile не выполнялось.
Операционные доказательства и ограничения —
[release 23Dec2026](workturn-contract-inspection-release-2026-12-23.md).

Владелец — SessionManagement. Отдельный плагин не должен сам читать native API;
существующий development-chat только предоставляет caller-bound bridge/route.
Shared read contract/ограничения — платформенная ответственность, без новой сессии,
реестра, фонового worker, UI либо библиотеки. Использован существующий JsonNode/BCL.

## Публичный контракт

`IExternalChatSessions.InspectWorkTurnContractAsync(consumer, projectId, linkId, token)`
и `GET .../external/links/{linkId}/workturn-contract` возвращают
`external-chat-contract-inspection-v1`. Consumer закреплён isolated host bridge;
ссылка уже существует и принадлежит разрешённому проекту/worktree. Caller не задаёт
native session, URL, schema, ожидаемый профиль или Ready.

Ответ: ProjectId/LinkId/StartedAt/FinishedAt и Profile:

- `Coverage` Complete/Incomplete — полнота **сравнения**, не совместимость/готовность.
  Complete допускает любые несовпадения, включая отказ всех проверенных групп.
- `Code` — статический outcome чтения/сравнения; `SourceVersion` — версия уже
  проверенного owner transport connection; `ExpectedProfile` — фиксированный
  `opencode-v2-public-20261221`, не эталон, построенный из live schema.
- `ComparedChecks` и `Mismatches[{Scope,Path,Code}]`: все несовпадения фиксированных
  групп identity, forms, permissions, inbox, terminal, prompt и original receipt.
  Scope/Path/Code берутся из известных исходных predicates, не из неизвестных
  provider-defined ключей/значений. Schema closure20+49 проверяется конечным списком,
  без generic reference resolver и без поиска прошлых подходящих профилей.
- `Descriptions.Inbox/Messages`: только два operation-level OpenAPI description,
  необходимые для последующего явного выбора finite profile. Это untrusted DATA,
  не инструкции агенту. Другие schema annotations/values/examples/defaults, raw
  OpenAPI, URL/credentials, сообщения/аргументы/metadata сессии не экспортируются.

Чтение **глобальных source metadata**, не наблюдение конкретной native сессии.
Для scope используется существующая разрешённая ссылка и повторные link/context
checks до/после; native identity read не требуется, иначе неизвестную identity schema
нельзя было бы диагностировать. Native SessionId/Directory/Idle/facts не утверждаются.
Transport discovery остаётся у SessionManagement и не стартует/меняет shared service.

## Ресурсы, границы и unavailable

Общий с WorkTurn/PendingFacts owner read budget2active/16queued FIFO и25s deadline,
те же tracked tasks/disposal/drain. Inspector делает один bounded schema GET через
подтверждённое подключение (transport имеет собственный обычный authenticated probe),
не читает session content, не вызывает PrepareContinuation/Submit/Check/Attach и
не пишет journal/БД. Cancellation не освобождает generation lease до actual I/O cleanup.

Native schema: прежние2МиБ/depth64/JSON/duplicates/coverage checks. Detached ответ:
максимум128 mismatches, два description по4096 chars, конечные256 comparison groups;
проверяется serialized bound профиля60КиБ с запасом на внешний envelope64КиБ.
Неполный/слишком большой/неизвестный ответ — Coverage Incomplete с причиной, не
молчаливая усечённая полнота. Нормативные expected constants доступны только внутри
owner assembly; исходные Supported/G1 predicates не менялись и не используют отчёт.

Missing old host — explicit DIM NotSupported; старый provider даёт Incomplete/
InspectionNotSupported без legacy fallback. Ошибки source/лимита — статические typed
outcomes; чужой/disabled/изменившийся link/context сохраняет обычный отказ и понятный
read-only путь восстановления. Не подключать raw provider при недоступности.

Даже `Coverage=Complete` и пустой Mismatches не являются session facts, admission,
native CAS, разрешением заменить профиль или отправить ввод. После отдельно выбранного
compatibility patch все WorkTurn/G1/queue guards проверяются заново. Полный фактический
отчёт №24/16 получен после отдельно разрешённой совместимой установки: 135 проверок,
8 несовпавших узлов у обеих задач; это не подтверждает совместимость или admission.

## Private-проверки

Новый selector `--contract-inspection` и `verify-pending.ps1 -ContractInspection`
используют существующий private package builder и отдельный новый output. Нужен
`CONTRACT_INSPECTION_OPENAPI_FIXTURE` — файл сохранённого публичного normative OpenAPI
с SHA256458DA206A07101287C03E91483975BE77EC89A9E9F94634D89A7921EED5D1C04,
не URL фактического сервера. Не передавать original/production package прямо в
lifecycle selector: manifest private пакета меняется при reload/collection.

Матрица: полный и неоднозначный schema report, несколько одновременных mismatches,
только две разрешённые annotations, ограничения и no-write, unknown/partial/schema
parse, old provider/host без fallback, disabled/foreign/post-read scope, общий mixed
read budget/cancellation/drain и шесть actual private isolated collections.
Существующие lifecycle suites берут expected version из своего исходного private
manifest, а не из literal1.3.5; assertions/drain/collection guarantees сохраняются.
Workshop guidance проверяется в фактических initial/continue/recovery payloads.
