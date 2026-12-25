# Адресная сверка workspace operation — №29

## Завершённая привязка сессии и последующая ручная работа

Отдельно согласованный узкий source-допуск: историческая задача `done` не резервирует
чат навсегда. Wrapper может оставить новую разрешённую **ручную** операцию без
привязки к прежней задаче, сохранив тот же SessionId, только вне её исходного
worktree, в non-queue ветке того же canonical Git-проекта. Done-коммит обязан быть
в main; Block/WaitReturnState, неподтверждённая delivery, nonterminal операции,
недоступные/живые terminal receipts и дублирующие assignments запрещают допуск.
В другом `wishes/*` worktree такой путь запрещён. Active сохраняет прежний lifecycle;
waiting/blocked/deferred/cancelled/review/new не превращаются в ручной обход.

Исторический Session/статус/receipt/очередь не меняются, задача не открывается снова.
Новая операция сохраняет обычный resource receipt и FIFO, но не пишет LockOperations
в завершённую задачу. Это не новое поручение, согласие на команды или право обхода
незавершённых состояний; текущая ручная работа должна быть отдельно разрешена.
Own CLI/Git/wrapper регрессия — `tests/wishes-closed-session-smoke.ps1` под invoke-verify.
Проверены оба реальных entrypoint: pwsh7 и Windows PowerShell5, 20 assertions PASS;
последующая callback suite — 45 PASS. Первый host-update отказал до admission/body
(`Created`, original `b3a33f52f825455081cde847693d48d1`) из-за отсутствовавшего в
.NET Framework `TrimEndingDirectorySeparator`; используется совместимый TrimEnd.
Исходная receipt сохранена, API не останавливался; отказ не считается обновлением.

## Потерянная завершающая запись — source №43

Владелец — прежний queue CLI и wrapper, не новый плагин/dispatcher. Когда receipt уже
Completed/Failed, а callback не записался в registry (например, Registry busy), старый
guard правильно не считает один exitCode доказательством завершения всех потомков.
Новый код различает **TerminalCallbackIncomplete**, не расширяя LegacyScopeIncomplete.

Предотвращение обычного сбоя: Close повторяет до трёх раз **только** idempotent
terminal metadata/callback с тем же operation ID и удержанным receipt lease.
Admission и тело команды не повторяются; при окончательной ошибке исходные
свидетельства сохраняются, автоматического снятия guard нет.

Для старого случая необходимо отдельное информированное решение владельца:

```powershell
# Сначала canonical status.capabilities.terminalCallbackRecovery ==
# workspace-terminal-callback-recovery-v1; никакого caller-provided evidence.
$view = & $cli inspect-operation -Id N -Session '<original>' -RequestId '<original32hex>' -Json | ConvertFrom-Json
# Только для fresh TerminalCallbackIncomplete и реального адресного согласия:
& $cli recover-terminal-callback -Id N -Session '<original>' -RequestId $view.requestId -ExpectedRevision $view.revision -Reason '<решение владельца и область>' -AcceptUnknownScope -Json
```

Original identity, branch/worktree, все connected receipts/results, OS inventory,
same-boot, Absent/Free, отсутствие обнаруженных потомков и CAS проверяются owner под
registry lock. Live/reused PID, access failure, missing/corrupt receipt или неполный
connected graph отказываются. Решение не утверждает отсутствия исторического
detached child: эта неполнота явно принимается человеком как policy exception.
Существующий `resolve-interrupted` продолжает отказывать terminal-случаю.

Сохраняется отдельная append-only `OperationCallbackRecoveries` запись: original IDs,
revision/fingerprint, reason, terminal outcome, `historicalScopeProven=false` и
предупреждение. Original receipt bytes, registry `LockOperations`, история и статус
не переписываются. Inspect сохраняет Unknown execution и `transitionEligible=false`,
но при свежем совпадении разрешает переход с
`transitionBasis=TerminalCallbackOwnerDecision`. Каждый wait/resume/block/finish
повторяет доказательства; прочие guards/доставка/слоты остаются прежними.

Повтор того же решения возвращает original event; другой reason/revision/evidence
не создаёт молча новое. После потери ответа читать original inspect/list. Новый UUID
не разрешает повтор оригинальной команды. Это не task resume, не prompt и не stop.
Публичный status отдельно показывает `lastCallbackRecovery` и предупреждение;
старый RPC `lastResolution` остаётся прежнего типа, установленный плагин не требует
подмены пакета ради нового CLI-действия. UI для нового подтверждения не добавлен:
это ограниченный operator/backend путь, не новая кнопка существующего Legacy resolve.

Проверка — `tests/wishes-terminal-callback-smoke.ps1` под invoke-verify: реальные
own CLI/process/Git, terminal Completed/Failed, потерянный callback и transient retry,
неизменность исходников истории/receipts, restart идемпотентность, stale/foreign/
corrupt/held/reused/live-child/OS-unavailable отказы и запрет new-UUID replay.
Изолированная проверка не доказывает применение к реальным №16/№41.

Проверка source 24Dec2026: 45 новых callback assertions PASS; прежние suites
owner-resolution, reconciliation, lock-lifecycle, blocked continuation и pool-status
PASS. Первый общий прогон остановился на AccessDenied при File.Move в собственной
blocked fixture; отказ сохранён. После read-only подтверждения свободных файлов
повторены только blocked/status — PASS. Старые production-команды не запускались.
CLI сохраняет независимую проверку фактической ветки для обоих видов owner decision;
старые legacy fingerprints и RPC resolution schema не расширялись новым событием.

Операционное применение 24Dec2026: source `e0726b709c559992e4c0d9e62e35f5aeec2fa396`
FF-интегрирован в canonical main; capability проверена у действующего CLI.
После адресного согласия «Да, выполнить этот план» в родительской сессии
`ses_d7699eeb4ffebNKe1NGMefsJPs` применён recover-terminal-callback только к:

- №41 `4c6314e8efdd47c1acdd00a78789c9f6`: Completed/0, decision 15:16:45Z;
- №16 `3103f4ca9ce749d1ab2f49e074ca5c53`: Failed/1, decision 15:16:53Z.

Свежие native facts обеих исходных сессий — Idle/no-pending; owner повторно проверил
terminal identity, Absent/Free, отсутствие обнаруженных потомков и original revision.
После записи проверены неизменные receipt SHA256, LockOperations, история и статус;
inspect подтвердил `transitionAllowed=true / transitionEligible=false`,
`TerminalCallbackOwnerDecision / historicalScopeProven=false`. Это не PASS прежней
команды и не доказательство полного исторического scope. Старое отдельное решение
№16 `f8be441f0bdf4f11b62809f448d67f9a` свежо подтверждено и не повторялось; Unknown
сохранён. Обе задачи штатно переведены в blocked до done43, освобождены слоты без
остановки исполнителей. №43 оформлена той же сессией через owner claim; второго
исполнителя не создавали. На этом этапе диспетчер остаётся намеренно Paused:
его Start и фактическое продолжение проверяются отдельно, не считаются выполненными.
Пакеты TodoGraph/OpenCode не устанавливались, push не выполнялся. №22 pending input
не является terminal callback и этой доработкой не исправляется.

Продолжение подтверждено 24Dec15:22Z: №43 штатно finished/done на
`e0f3d9e731774e9479333124a19b76580ba22203`, dispatcher возобновлён один раз через
canonical Start; PID96448, фактический singleton, свежий heartbeat, state Running,
issues=[] подтверждены публичным status. Начальный старый heartbeat до окончания
первого прохода не выдавался за новое подтверждение. №16 и №41 получили по одному
штатному dependency continuation с сохранёнными исходными сессиями/worktree;
delivery Sent затем подтверждён **реальным owner progress** через SessionManagement:
№41 читает recovery/main и продолжает прокрутку; №16 создала отдельную corrective
child-entry проверку, не replay исходной 3103-команды. Native Running/no-pending
подтверждены у обеих. Это восстановление работы, не завершение их предметных задач.
№22 остаётся Idle с queuedInput=true: действующий IExternalChatSessions умеет читать
факт наличия ввода, но не его состав/адресное пробуждение. Документированный native
inbox PATCH не вызывается в обход SessionManagement. Необходимость расширить этот
общий контракт и применить совместимое обновление требует отдельного решения.

[Proposed, не согласовано: предложение workspace custody](wishes-custody-contract-proposal.md).

## Статус первого среза

Reconciliation API интегрирован в canonical main коммитом `7b804f6`; capability
всё равно проверяется у фактического owner перед вызовом. Новый owner-resolution
срез ниже существует только **в ветке №29**, ещё не установлен в canonical main.
UI-действие в OpenCode и надёжный учёт полного scope новых wrappers не реализованы;
вся задача ещё не завершена.
Реальные receipts №16/№21 не сверялись с записью и не менялись.

## Отдельное решение владельца: `workspace-interruption-resolution-v1`

Согласованный человеком policy exception для legacy coverage gap реализуется в
ветке №29; это не custodian и не доказательство завершения. Применение к реальным
№16/21 требует отдельного адресного согласия после проверки. Canonical capability
`operationResolution=workspace-interruption-resolution-v1` проверяется до вызова:

```powershell
$view = & $cli inspect-operation -Id 42 -Session ses_owner -RequestId '<original-32hex-id>' -Json | ConvertFrom-Json
# Только после явного решения человека, и только reasonCode LegacyScopeIncomplete:
& $cli resolve-interrupted -Id 42 -Session ses_owner -RequestId $view.requestId -ExpectedRevision $view.revision -Reason '<конкретное решение владельца>' -AcceptUnknownScope -Json
```

Новый `reasonCode` в текущем proof различает `LegacyScopeIncomplete`, `LiveScope`,
`UnknownEvidenceUnavailable` и `LocalExecutionExcluded`. Только первый допускает
resolve: все original connected receipts Executing/Delegating, валидны и прочитаны;
original identities/paths/parent-child подтверждены, процессы Absent, leases Free,
нет наблюдаемых потомков, original start в текущей подтверждённой загрузке ОС.
Живой scope, reused PID, отсутствующий parent, foreign path, ошибку доступа,
missing/corrupt receipt и неизвестный OS inventory флаг НЕ отменяет.

Под registry lock проверяются owner/session/worktree/branch, свежий ExpectedRevision,
явный AcceptUnknownScope и непустая причина до 2000 символов. Сохраняется отдельное
append-only `OperationResolutions` событие: contract, original requestId и
coveredRequestIds connected children, ownerSession, sequence, resolvedAt,
originalRevision, sourceProofFingerprint, reasonCode, reason,
acceptUnknownScope=true, decision=InterruptedUnknown, outcome=Unknown,
historicalScopeProven=false и предупреждение
«Прервано; исход неизвестен; закрыто владельцем. Историческая полнота scope не доказана».
Original receipt bytes, LockOperations/phase/exitCode/UUID/command/parent-child,
OperationReconciliations, task status и History не изменяются. Resolve не запускает
команду, prompt, stop, update или task transition.

Неизменный повтор original ID + original ExpectedRevision + та же причина возвращает
исходный event, включая после рестарта CLI и конкурентного вызова. Изменение причины,
covered child вместо original root или изменившееся evidence — отказ, не новая запись.
Неизвестный ответ сначала проверяется inspect/list, не новым UUID. Лимит 1024 решений.

Inspect сохраняет фактические executionState=Unknown, outcome=Unknown,
transitionEligible=false. Отдельные свежие поля transitionAllowed=true,
transitionBasis=OwnerResolution, historicalScopeProven=false указывают лишь policy
допуск управления задачей; lastResolution — историческое событие. Для Quiescent
transitionBasis=QuiescenceProof не заменяет прежнюю обязанность сохранить сверку.
Wait/resume/finish заново проверяют original connected fingerprint/Absent/Free и
все прежние ownership, branch/worktree, slot, delivery, native workflow и dependency
guards. Новые receipt/process evidence снова запрещают переход. Root решение
покрывает только проверенные connected original IDs, а не произвольный UUID.

Status сохраняет отдельные lastResolution/resolvedAt и предупреждение даже после
wait/resume/finish; это не свежая проверка и не Quiescent/PASS. Компактный status
не запускает полный OS inventory. Ошибка guard и nextAction ведут к inspect →
адресному explicit resolve только для LegacyScopeIncomplete, не к обходу Unknown.

Новый lock-state отвергает точный original command под новым UUID после принятого
Unknown-решения. Сравнение ordinal исходного текста, без shell classifier;
проверка выполняется до регистрации/допуска команды. Wrapper может оставить свою
новую Queued/Failed receipt, но команда не достигает Executing. Отдельный human
retry contract вне scope и не реализован; другого waiver/force нет. Неидентичный
текст не доказывает иной смысл или безопасность будущей работы.

Проверка — own repo/queue/process fixtures, без реальных №16/21:
`& scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/wishes-owner-resolution-smoke.ps1'`.
Сценарий включает actual interrupted connected wrappers, Unknown отдельно от policy,
неизменность bytes/history, restart/concurrency, wait/resume/finish own worktree,
отказы при изменении receipt/lease/access и exact replay. Test-local OS fixtures
проверяют reused PID, live descendant, OS access failure, missing parent/foreign path;
production API не принимает caller evidence. Реальная установка и №16/21 здесь не
проверены и не выполняются; UI не меняется.

Проверка этой реализации (18Dec2026): wrapper request
`2dc3d27c33fa4fbd9922ce38b5604851` Completed/0, own session
`wish29-owner-resolution-child-b73e1a9c`. В одной защищённой цепочке прошли
`tests/wishes-owner-resolution-smoke.ps1`, `tests/wishes-reconciliation-smoke.ps1`,
`tests/wish-pool-status-smoke.ps1`, `git diff --check`.
Own resolution result: `artifacts/wishes-owner-resolution-proof/5dbb4c3064ba41da928b86826ee0d11d/result.json`;
reconciliation `4db309aae17b4c7fb3dd7014dc90d428`, status
`0987cfac96ca42038909c7397aea60be` в соответствующих artifacts proof-каталогах.
Полный лог: `artifacts/wish29-owner-resolution-verification-correction2.log`.
Первый exit0 прогон имел неполную проверку отрицательных вызовов из-за `$args`
в самом новом fixture; исправлен, отрицательные guards перепроверены. Второй
корректирующий проход добавил текущий reasonCode в идемпотентный ответ старой
сохранённой сверки без изменения durable event и проверил этот legacy-schema случай.
Независимое review ещё не выполнено, эти результаты не разрешают real resolve16/21.

Владелец — существующие `wishes.ps1` и `wish-lock-lifecycle.ps1`; данные остаются
у очереди, receipts — у original wrapper. Ни TodoGraph host, ни новый dispatcher,
ни AInbox не участвуют. Для хеширования/обхода используются штатные .NET коллекции,
SHA-256 и Windows CIM; внешняя библиотека для этого среза не нужна.

## Контракт `workspace-reconciliation-v1`

Сначала проверяется canonical `status.capabilities.operationReconciliation`.
Поддержка в worktree не означает поддержку у запущенного canonical owner.

```powershell
# Условный пример; не применять к чужой задаче без адресного разрешения.
$cli = '<canonical-root>/scripts/wishes.ps1'
$view = & $cli inspect-operation -Id 42 -Session ses_owner -RequestId '<original-32hex-id>' -Json | ConvertFrom-Json
& $cli reconcile-operation -Id 42 -Session ses_owner -RequestId $view.requestId -ExpectedRevision $view.revision -Json
```

`inspect-operation` — read-only. `reconcile-operation` повторяет проверку под
registry lock и сохраняет отдельный `OperationReconciliations` event, не меняя
статус задачи, original receipt/UUID, LockOperations, parent/child, command,
ветку, сессию или dispatcher. `RequestId` ищется у указанной задачи; произвольные
пути, caller-provided outcome/exitCode/evidence и force не принимаются.

`ExpectedRevision` — SHA-256 исходных свидетельств и текущего task status,
полученная через inspect. При изменении результата нужна новая **сверка того же
ID**, не новая команда. Повтор неизменного результата возвращает прежний event
с теми же sequence/checkedAt; конкурентные вызовы сериализуются. Неизвестный
ответ записи сначала сверяется inspect/list по тому же ID. Никаких prompt,
build, update, повторов команды, остановок процессов и удаления locks нет.

Ответ включает:

| Поле | Смысл |
| --- | --- |
| `requestId`, `revision`, `proofFingerprint` | Original ID, версия наблюдения и свидетельств |
| `checkedAt`, `persisted`, `sequence` | Время наблюдения; сохранён ли результат; номер сохранённого события |
| `executionState` | `Running`, `Quiescent` или `Unknown` для connected scope |
| `outcome` | `Completed`, `Failed`, `InterruptedBeforeExecution` или `Unknown` исходной команды |
| `transitionEligible` | Дальнейшее локальное выполнение исключено; само по себе это ещё не сохранённый допуск |
| `message`, `nextAction` | Причина и следующий безопасный шаг |
| `scope` | Original parent/child IDs, receipt hash, phase/exitCode, lease, owner identity и наблюдаемые потомки |

`Quiescent + Unknown` не означает успех, отсутствие побочного эффекта или
разрешение на retry. Перезагрузка ОС не отменяет уже совершённый эффект, включая
внешние операции. `finish` интегрирует проверенную задачу, а не утверждает успех
старой команды; её Unknown остаётся в истории.

## Свидетельства и ограничения legacy

- Сверяются owner session, штатные worktree/branch, неизменная original identity,
  resource path, start-time, хеш receipt, допустимое развитие lifecycle и terminal
  exitCode. Connected parent/child graph проверяется целиком; cycle/missing parent
  и неоднозначные записи не допускают переход.
- Живой owner, зарегистрированный или обнаруженный OS child, held receipt lease
  удерживают guard. Reused PID, missing/corrupt receipt и ошибка доступа — Unknown.
  Ошибка inventory не становится пустым деревом.
- Фазы Created/Queued/Acquired при доказанно отсутствующих owner/children/lease
  подтверждают прерывание до допуска пользовательской команды. Wrapper сохраняет
  Executing до исполнения command, поэтому регресс фазы из Executing запрещён.
- Для старого Executing/Delegating одного пустого текущего дерева недостаточно:
  промежуточный процесс мог уже исчезнуть, оставив неучтённого потомка. Даже
  terminal outcome не доказывает завершение произвольных detached children.
- Первый срез умеет исключить дальнейшее **локальное** выполнение legacy scope
  по подтверждённой загрузке ОС позже всех original receipts, но не инициирует
  reboot. Identity ambiguity/lease/read failure по-прежнему запрещают допуск.
  Новое полное execution-scope evidence требует следующей согласованной итерации,
  а не пользовательского флага «считать завершённым».

Сохранённое quiescence evidence проверяется заново перед переходом. Новая запись
сверки не обходит delivery Unknown, dependencies, agent-slot admission, ownership,
branch/worktree и существующий native-idle/pending workflow. Если wrapper пропал
до terminal callback и в реестре остался Executing/Delegating, требуется адресная
сверка, а не просто terminal-фаза файла без подтверждённого полного scope.

Лимиты: существующие 256 original operations, 64KiB на receipt, до 1024 событий
сверки на задачу, до 32768 OS processes и 4096 наблюдаемых потомков одного wrapper.
CIM операции имеют timeout 10s; один inventory обслуживает connected component.
Превышение лимита/ошибка — Unknown или адресный отказ, не автоматическая очистка.
Публичный status не запускает OS inventory: `operationsRequiringInspection`
содержит оригинальную команду/ID, дешёвое observation и историческое
`lastReconciliation` с его настоящим временем. Это не свежий transition admission.

## Проверки и повтор

```powershell
& scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/wishes-reconciliation-smoke.ps1'
```

Тест создаёт отдельные own Git/queue/worktree и процессы. Реально проверяются
crash до эффекта, живой child после parent exit, остановка только fixture child,
Unknown после исчезновения процессов, запрет wait/defer/block/finish, успешная
адресная сверка до исполнения и resume, stale revision, foreign owner, restart,
конкуренция и неизменность original receipt. Helper fixtures отдельно проверяют
boot evidence (без настоящей перезагрузки), reused PID, held lease, terminal
outcome отдельно от quiescence, missing/corrupt/sharing-denied receipt,
inventory failure, cycle/missing parent и изменённую команду.

Реальный after-reboot runtime, новый contained runner и установленный TUI здесь
не проверены. Этот документ не утверждает готовность всей возможности.

## Свидетельства первого этапа (18Dec2026)

- Финальный owner fixture: `artifacts/wishes-reconciliation-proof/f83ea19791d743c2b82a1c63b433fcd3/result.json`, PASS.
- Issued admission: `artifacts/wishes-issued-proof/f61c4e5e951e4cd0a237801e06a3707c/result.json`, PASS.
- Предшествующая regression chain `a9ae608a832d4a9fb7ffb4b695d2eeb7`
  завершилась Completed/0: actual lifecycle, blocked/dispatcher, wishes и public
  status PASS. Последующие owner helper/validation изменения проверены финальным
  targeted fixture выше; вся широкая цепочка после них повторно не запускалась.
- Generic workspace-lock smoke не PASS: terminal Failed/1, request
  `da43ecb85663485f954389be38ed6d49`, лог
  `artifacts/wish29-workspace-lock-recovery.log`. Старый nested fixture без своего
  Git обнаруживает enclosing canonical repo/session; callback не подтверждён,
  есть CLIXML transport errors. Отдельное наблюдение
  `BSR-cdb14b9e664921e62b03468f4582c09c`; production guards не обходились.
  Следующий plugin-update-lock smoke в этой цепочке не запускался.
- Первый owner прогон завершился на Windows Access denied при atomic replace
  own registry. Следующие targeted прогоны прошли; причина первого отказа не
  установлена. Он не засчитан как PASS и не скрыт повторным результатом.

Server restarts не привели к повтору completed проверок или неизвестных команд:
исходные wrapper request IDs сверялись по canonical list и receipts. Указанные
failed requests сохранили свои receipts; ручной reconciliation не применялся.

## ITR-003: исследование named Job (18Dec2026)

Отрицательный результат важен: сохранённое имя Job само по себе не даёт
надёжного восстановления scope после crash. В собственном Windows fixture без
KILL_ON_JOB_CLOSE до смерти root подтверждено членство в inherited/nested Job;
после смерти root свежий observer получил missing/error 2, хотя точная identity
leaf оставалась живой. В отдельном сценарии `Win32_Process.Create` до crash
root присутствовал в Job, а созданный через CIM leaf с подтверждённым PID — нет;
после crash Job также был missing, а leaf жив. Leaf затем вышел по release gate.
Флаги Job были нулевыми, повторное создание открытого имени дало collision 183.
Missing не доказывает quiescence; внутренняя причина недоступности имени не доказана.

Даже доступный для запроса пустой Job описывал бы только его ограниченный domain,
а не завершение произвольной команды с внешней делегацией. Это контрпример к
использованию имени или пустого Job как универсального доказательства для guard.
Полный результат и ограничения: [research README](../tests/WishOperationScopeSpike/README.md),
снимки `artifacts/wish29-scope-spike-4c9e72-correction1/`, оригинальный receipt
`b29c61742bdc45db8d6310180eacb4b7` (Completed/0 означает завершение эксперимента,
не успешное восстановление). Независимый полный прогон относится к предыдущей
ревизии; после исправления независимо проверены пять затронутых predicate-тестов
(`60dbc0d657034f9d93c72f057859b54a`, Completed/0), а не весь исправленный runner.
Итоговое review ожидается.

Для отдельного выбора человеком, не как принятое решение: исследовать независимо
переживающего wrapper хранителя handle и gate назначения до исполнения только для
ограниченного domain команд; crash хранителя оставлять Unknown. Для внешней
делегации нужны отдельные receipts владельца. Custodian, production guard release,
пустой открытый Job и произвольные команды здесь не проверены. Автоматическое
завершение процессов, второй dispatcher и безусловное снятие guard не предлагаются.
Production поведение этим исследованием не менялось; UI не реализован, API не
установлен в canonical owner, реальные receipts №16/№21 не менялись.

## ITR-004: независимый хранитель handle — только исследование

В ограниченном собственном fixture хранитель вне Job независимо открыл QUERY handle;
ready/ACK до crash фиксировали PID/start, generation и исходное имя. После crash
root свежий наблюдатель видел живой leaf в Job; после release leaf свежий QUERY
вернул EMPTY при живом хранителе. При потере хранителя свежий QUERY вернул
missing/error 2 при живом leaf: доказательство остаётся Unknown. Флаги Job — 0,
KILL_ON_JOB_CLOSE не применялся, production Stop не менялся.

Исправленный прогон `eed28b2a1bdc4296a31ca74f732d9e84` Completed/0:
`artifacts/wish29-custodian-itr004-c8a71e-correction1/`. Независимый прогон
`e0d1624b3dcd46f3aa499f71becbe1d3` Completed/0:
`artifacts/wish29-custodian-independent-f4b927/` и соответствующий wrapper log.
Это PASS ограниченного эксперимента, не продукта. Предыдущий прогон
`e61e6597f1074eb2834034572285ff98` Failed/1: наблюдение живого leaf было
пропущено из-за неограниченного ожидания pipe EOF. Исправление отделило root exit
от ограниченного drain; удержание pipe handles потомками — лишь гипотеза,
согласующаяся со временем наблюдений, не доказанная причина.

Внешняя CIM delegation и произвольные команды этим scope не покрыты. Не проверены
production restart/reconciliation и guard admission, ACL, reboot, hostile IPC,
повторное использование имени, гонки и x86. Исследование не разрешает production
implementation или снятие guard. Принятие ITR-004 человеком не подтверждено;
review этой правки документа ещё требуется.
