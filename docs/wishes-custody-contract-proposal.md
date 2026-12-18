# Предложение: workspace custody для ограниченного scope

**Proposed, не согласовано и не реализовано.** Это design-only предложение для
выбора человеком, не действующий контракт и не разрешение на реализацию или
ослабление guards. Принято исследование `7541df5`, а не это проектное решение.

## Основание и граница

Владелец предполагается существующий wishes/lifecycle, без нового dispatcher,
службы, плагина, TodoGraph host или native Session registry. Текущие wrappers
`invoke-verify` и `invoke-plugin-update` принимают произвольный PowerShell Command;
update делегирует verify. Изученного production domain, полноту которого можно
доказать пустым Job, нет. Первый API `7b804f6`, исследования `859ccbc` и `7541df5`
локальны и не означают установки в canonical owner.

В принятом ограниченном исследовании keeper вне Job с явным QUERY без inheritance,
привязанный к PID/start, generation и имени, переживал crash root: свежий QUERY
видел leaf, после его release — EMPTY при живом keeper. Потеря keeper оставляла
Unknown; `Win32_Process.Create` мог создать leaf вне Job. Исследовательский ACK
был после создания leaf и не доказывает production assignment до исполнения.

## Предлагаемая capability и наблюдение

Canonical negotiation: `status.capabilities.operationCustody` равна
`workspace-custody-v1`. Старый canonical сохраняет legacy поведение; операция,
явно требующая custody, отказывается до исполнения, без тихого downgrade. Не
предлагаются caller flags для force, scope или предоставления evidence.

Опциональная custody projection в inspect/reconcile: `rootRequestId` исходного
root, `generation`, `baselineHash`, `state` (`Starting`, `Held`, `Lost`,
`Released`, `Unknown`), `membership` (`Members`, `Empty`, `Unknown`),
`coverage: ObservationOnly`, `checkedAt`, `reason`. Например, `Empty` вместе с
`coverage=ObservationOnly` оставляет `executionState=Unknown`, `outcome=Unknown`,
`transitionEligible=false`: пустой Job — не полнота произвольной команды.
Status показывает последнюю observation как историческую; свежий адресный query —
отдельное действие, не подмена времени исторической записи.

Original receipts, UUID, command, parent/child и история неизменны. Reconciliation
остаётся отдельным идемпотентным событием с semantic fingerprint без nonce и
времени. При stale `ExpectedRevision` нужен новый inspect того же original ID,
а не повтор команды; остальные ownership, delivery и lifecycle guards сохраняются.

## Предлагаемый lifecycle

- До запуска проверять доверенный неизменный source/fingerprint, Windows x64,
  тот же host/boot/OS session/SID. Keeper вне Job удерживает original handle;
  предпочтительна явная duplication, fallback через OpenByName не допускается.
- Worker назначается в Job до **любого** пользовательского кода. Pinned identity,
  ACL-bound nonce challenge и ready ACK связывают generation и baseline. Только
  после durable original admission открывается одноразовый gate.
- `InterruptedBeforeExecution` до gate допустим лишь при доказанно необратимо
  закрытом gate. Потеря ACK или keeper, replay, отказ доступа, truncation или
  изменённая identity дают Unknown. Гонки gate/assignment ещё не доказаны и
  требуют будущих тестов; этот текст не утверждает их безопасность.
- Read/query и повторная проверка требуют непрерывной keeper lease/identity.
  Возможный будущий admission требует доказательства удержания до атомарного
  решения; прошлый EMPTY в файле недостаточен. Нет изменений KillOnClose,
  breakaway, Stop или Terminate. Ограниченный выход keeper лишь закрывает его
  handle и теряет доказательство, а не убивает children.
- Не более девяти root custody reservations, включая startup и orphans, в durable
  metadata существующего владельца. Проверять бюджет и отказывать при исчерпании
  **до spawn**. Nested child переиспользует проверенный root; environment не
  авторизация. Свободный issued slot не обходит этот бюджет.
- Обычный release: original root завершился, gate закрыт, свежий query пуст,
  owner записал результат и получил release ACK. Caller release button не нужен.
  Неопределённость любого условия сохраняет guard и требует адресной проверки.

## Отдельный будущий closure adapter — не одобрен

Потенциальный adapter принадлежит фактическому владельцу операции и формирует
типизированную закрытую операцию из доверенного source и аргументов. Он исключает
произвольные hooks/services либо проверяет authoritative receipts **всех** внешних
владельцев по original IDs. Shell prefix, имя скрипта, обещание caller и пустой
Job не доказывают closure. Без проверенного domain — только observation, без
изменения guards. Legacy №16/№21 не получают нового scope: только original receipts,
и отдельная адресная запись лишь после разрешения человека и проверки canonical API.

## Решение человека

- **A:** сначала observation-only безопасный протокол и fixtures. Сам по себе он
  **не решает** Unknown slot blocker и не достигает всей цели пожелания.
- **B:** сначала выбрать первый реальный owner-specific closed command domain и
  authoritative external receipts. Это ближе к guard admission, но domain пока
  не выбран; придумывать его или объявлять проверенным нельзя.

Оба варианта — предложения, не автоматическое согласие. Постоянная служба и shell
classifier не предлагаются. Реализация и изменение общего контракта требуют
отдельного решения и разрешения.

## Будущая проверка, не выполнена

Fixtures должны покрыть crash до/после gate; потерю keeper во время query,
reconcile и transition; nonce/ACL/source/fingerprint/reuse/Windows session errors;
query truncation и внешний CIM вне Job; один keeper на nested root и backpressure
десятого root; старый canonical и PS5/PS7; budget/orphan release/restart; сохранение
legacy Unknown. Также нужны доказательства assignment-before-execution и атомарного
admission при гонках. Тесты, реализация и production admission здесь не выполнялись.
