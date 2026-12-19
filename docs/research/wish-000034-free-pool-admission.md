# №34: выполнение любым свободным пулом — исследование

Статус: **локальная граница согласована пользователем 19Dec2026; source реализован и проверен операционными fixtures; canonical поставка ещё не выполнена**.
Решение: один текущий dispatcher и три взаимозаменяемых слота; без межпроектных независимых пулов, изменения native chat/worktree и повторной отправки prompt. Сохраняются admission/ownership, зависимости, Unknown и guards; работа №31/35 не дублируется.
Baseline: `da12e545bfb55ff19e6a2f44be1c8675e31d3e74` (18Dec2026).

## Проверенные факты исходного baseline

1. `scripts/wish-pool.ps1:137–142` удерживает singleton `pool.lock`.
   Здесь один dispatcher, а `pool-1/2/3` — имена его слотов (`:160–168`),
   не три независимых процесса/межпроектных пула.
2. `ResumeDependencyWish` (`:105–117`) отказывается продолжать Ready-зависимость,
   если прежний `job.Agent` занят, даже когда свободен другой слот.
3. Owner `scripts/wishes.ps1` делает admission под `registry.lock` (`:61–68`):
   максимум 3 active, максимум 9 active + blocked resource reservations (`:151–158`).
   Это существующий межпроцессный admission, не локальный semaphore одного запроса.
4. `resume/prepare-resume` (`:330–348`) требуют свободы прежнего Agent;
   `lock-state/Acquired` (`:256–264`) также ждёт прежний слот. Один dispatcher patch
   не исправит owner и возвращение исходного resource wrapper.
5. Session ownership проверяется отдельно (`:175`). Worktree/branch, зависимости,
   executing/unknown операции и delivery guards должны оставаться обязательными.
6. Продолжение имеет durable `ResumeDelivery` и исходный caller-assigned message ID.
   `Prepared` предшествует `Sending`; `Sending/Unknown` не допускают повторный POST
   и освобождение active reservation. Это не заменяется подсчётом свободных мест.
7. `tests/wishes-blocked-smoke.ps1:45–47` и
   `tests/wishes-lock-lifecycle-smoke.ps1:73–76` явно закрепляют прежний слот.
   Их нужно адресно изменить и дополнить конкурирующими процессами, а не только
   обновить ожидаемую строку. Тесты в этой discovery не запускались.
8. Canonical `status -Json` сообщает `wish-queue-status-v1`, lock lifecycle,
   reconciliation и interruption-resolution capabilities. Capability передачи
   слота сейчас не объявлена. Source admission совпадает с текущей main.

## Владельцы и UI

Очередь/атомарные переходы принадлежат существующему `scripts/wishes.ps1`,
выбор и доставка — существующему dispatcher. `boy-scout-wishes` читает проекцию;
он не должен самостоятельно назначать Agent или вести второй реестр.
TodoGraph host/API/SessionManagement этой доработкой не затрагиваются.

№27 владеет общим кодом/центральным обновлением плагина и подключением проектов;
его постановка прямо исключает автоматическое объединение очередей и новый
глобальный dispatcher. №33 зависит от №27 и добавляет TranslationWorkbench/UI.
Оба blocked, их исходники/назначения здесь не изменялись. №34 не должен молча
расширять их границу до межпроектного исполнения.

Пользовательский результат — готовая к допустимому продолжению задача не ждёт
лишь потому, что прежний слот занят. Новый экран не нужен: статус/назначение
показываются существующей проекцией. UI-патч №27/33 не дублируется.

## Почему одного семафора недостаточно

Счётчик разрешений задаёт только верхнюю границу параллелизма. Он не связывает
permit с task/session/continuation, не исключает два допустимых претендента на
одну задачу, не сохраняет неопределённую доставку после restart и не проверяет
dependencies/native pending. Нужны общий конечный admission **и** атомарная
task reservation/передача, плюс прежний delivery lifecycle.

Для текущего одного реестра предпочтителен существующий registry admission,
а не новая библиотека/локальный `SemaphoreSlim`: CLI и resource wrappers работают
в разных процессах; процессный semaphore не охватит их. Межпроектный общий
бюджет потребует отдельного решения владельца общего ресурса; общий UI package
сам по себе такой бюджет не создаёт.

## Исходное предложение минимальной границы (согласовано)

- Сохранить текущий singleton dispatcher и лимиты 3 active / 9 issued.
- В owner атомарно выбирать свободный `pool-1/2/3` при допустимом resume,
  prepare-resume и возврате исходной resource-команды. Предпочитать прежний,
  если он свободен, иначе следующий свободный в стабильном порядке.
- В одной защищённой owner-транзакции повторно проверить guards и сохранить
  смену Agent с previous/new slot и причиной в истории передачи. Session,
  worktree/branch, зависимости и original receipts не переписывать.
- Связать проверку ожидаемого предыдущего назначения/continuation с записью,
  чтобы устаревший претендент отказал, а не выполнил вторую передачу. Формат
  capability/параметров и записи истории согласовать до production patch.
- Изменить dispatcher так, чтобы занятость прежнего слота не отсекала задачу;
  окончательное решение остаётся у атомарного owner, не у предварительного list.
- Возврат живого wrapper не отправляет prompt и не создаёт новую operation.
  Prepared/Sending/Unknown не переносить ради освобождения reservation.
- Обновить относящиеся к этому инструкции и existing owned fixtures; добавить
  гонку двух независимых CLI-процессов и restart-проверку original delivery ID.
- Не запускать второй dispatcher, не менять реальные чужие назначения для теста,
  не устанавливать плагин и не включать межпроектные очереди.

## Решение пользователя

19Dec2026 пользователь выбрал только один current dispatcher и три
interchangeable slots, без изменения native chat/worktree и повторной отправки
prompt. Независимые межпроектные пулы исключены. Адресное решение доставлено
`msg_tg_external_ab680f21ea8241abb5a710a82af6ade3`; повторного согласования этого
объёма не требуется. №31/35 не дублировать. Первоначальный resume отказал из-за
занятого pool-1; после свежего освобождения штатный resume 13:04:04Z успешно
вернул original №34/session/worktree в active. Guards не обходились.

## Реализация и проверка source

Main интегрирована FF до `cd2640e`, включая status-independent transition guards.
В существующем owner добавлен выбор слота под registry.lock и запись
`History[].slotTransfer` в переходе active; отдельный semaphore, реестр, CLI
action или trusted caller-selected слот не вводились. Проекция объявляет
`executorAdmission=interchangeable-slots-v1`. Dispatcher больше не отсеивает
готовую задачу только из-за прежнего занятого Agent, но сохраняет native/pending
и pre-send guards. Original wrapper также допускается на иной свободный слот.

Полный прогон 19Dec2026 прошёл через `invoke-verify.ps1`, session
`ses_d7601e3ebffe2uVkuMypFm5wNH`, original request
`ab88f76a2e354a97840b63ed93c03481`, Completed/exitCode0:

- `tests/wishes-slot-admission-smoke.ps1`: два настоящих CLI-процесса на одну
  continuation — один победитель; два разных task на последнее место — один
  победитель; полный лимит, identity/dirty context/history, Pending/owner/stale
  revision, restart и original Unknown ID сохранены.
  Proof: `artifacts/wishes-slot-proof/c110dabfd95843928af8829c4d9d9ef6`.
- `tests/wishes-blocked-smoke.ps1`: actual singleton dispatcher с mock-native,
  busy/form/permission/inbox запрещают перенос/передачу, прежний слот занят,
  другой свободен; одна original-session delivery; Prepared/Sending/Unknown
  crash/restart без повторного POST.
  Proof: `artifacts/wishes-blocked-proof/6ba4f81cefe54b7fba34aa3c8b82f142`.
- `tests/wishes-lock-lifecycle-smoke.ps1`: actual wrappers/processes/FIFO,
  полный admission удерживает original команду; освобождение другого слота
  допускает её ровно один раз с прежним request/session. Nested update,
  cancel/defer, crash Unknown и shared admission остаются корректны.
  Proof: `artifacts/wishes-lock-proof/271fa1d751fa45bb867aca8aadc085e3`.
- `tests/wishes-transition-guards-smoke.ps1`: 196 запретов,
  `Temp/opencode/queue-transition-guards-fixture-89a85455bb794a648402bf626c6d802a`.
- `tests/wishes-smoke.ps1`, `tests/wish-pool-status-smoke.ps1` и
  `node tests/agent-continuation-smoke.mjs`: PASS (10 ambient clauses,
  19 scenarios, 17 unsafe mutations rejected).
  Status proof: `artifacts/wish-pool-status-proof/a0a6528aa51a4f7da6d4fc5e774a6efa`.

Команды повторения — в разделе №34 `docs/wishes-dependencies.md`; fixture
инструкции дополнительно проверяют capability/Unknown boundary из AGENTS и
реальный текст dispatcher handoff до доставки.
Сохраняемые result JSON, race outcomes и wrapper stdout/stderr скопированы вне
удаляемого worktree: `C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/wish34-proof-ses_d7601e3ebffe2uVkuMypFm5wNH`
(подкаталоги slots/dispatcher/wrappers/guards/status). Исходники сценариев сохраняются
в Git; runtime fixture repo/посторонние данные в коммит не включаются.

## Оставшаяся поставка и ограничения

Canonical очередь/реальные сессии не использовались как fixture, production
prompt/переназначений ради проверки нет. UI не менялся, новый TUI/Chrome прогон
не требуется; существующая проекция Agent/slots проверена owner fixture.
Реальный dispatcher ещё использует старые загруженные функции: на read-only
проверке PID95428, Running, paused=false, issues=[]; автозапуск установлен.
Для полной активации нужен отдельный согласованный штатный graceful Stop →
canonical finish из основной копии → Start и read-only проверка нового
heartbeat/held singleton/версии source. Это не host/plugin update и не остановка
native agent sessions; нельзя запускать второй ручной пул. До этого source не
объявляется работающим canonical обновлением. Push не выполнялся.
