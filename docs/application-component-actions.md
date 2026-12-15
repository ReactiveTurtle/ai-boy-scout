# Отдельные действия компонентов запуска

Статус26.11.2026: SDK срез ITR-055 принят; journal/HTTP, project build и UI срезы
ITR-056–058 проверены в isolated native/Chrome fixtures. Compatible host и пакеты
application-launch1.2.6/service-management-launch1.0.4 установлены штатно (ITR-060),
installed bytes/data/recovery/Chrome PASS. В ITR-063 после двух адресных human кнопок
закрыт только учёт старых launch attempts (original136471/153440 → stopped159686/159695,
applied), история сохранена, внешние эффекты не объявлены проверенными. Host обновлён;
независимый профиль применён через CAS, пять отдельных карточек и rebuild проверены
в установленном Chrome wide/narrow без Start/Stop. Реальный SM/rebuild не запускались.
Evidence — `.agent-work/tasks/service-management-launch-plugin/ITR-063-dialog-stopped-confirmation.md`.

## Владельцы и минимальная граница

Project provider владеет смыслом и реализацией действия. Общий application-launch
отображает объявленное действие без знаний об именах API/UI конкретного проекта.
Host обеспечивает discovery/проверки/isolated lease и адресную durable admission/квитанцию.
Ни manifest, ни metadata, ни native callback не являются
разрешением. Нельзя подменять новое действие component Start или fake service.

## Optional SDK

`IApplicationLaunchProvider.ComponentActions` по умолчанию пуст; `StartActionAsync`
по умолчанию возвращает NotSupported, без вызова StartAsync. Сохраняется прежний
export `application-launch-provider`, новые exports/IDs не добавляются.
Для нового метода нужны совместимые **общие ModuleContracts и host typed proxy**;
одного scoped обновления DLL/JS плагина поверх прежнего host недостаточно.
Изменение общего контракта публикуется только штатным полным host update, с прежними
journal/lifecycle проверками и отдельно проверенными пакетами. Не добавлять marker
или менять runtimeMode ради обхода несовместимого установленного SDK.

`ApplicationComponentAction(Id, Component, Title, Description, Contract)` задаёт
технический ID, точный компонент и видимый смысл. До16actions, ID1..48 lower ASCII
letters/digits/hyphen с первой буквой; component1..64 ASCII letters/digits/underscore/
hyphen с первой буквой. Title1..80, description1..1000, contract1..128; непустой plain
text без control characters, уникальная пара(component,id) без учёта регистра.
Действия допускаются только при SupportsIndependentComponents=true.

`ApplicationComponentActionRequest(OperationId, ActionId, ExpectedContract, Service)`
содержит nonempty UUID исходной операции и существующий host-owned single-service
snapshot. ComponentName=ServiceName=единственный SelectedComponents. Новый shell
command/path от потребителя в request не добавляются. Input collections отделяются
до первого await. Имена/тексты metadata копируются в bounded shared-owned records.

Потребитель использует `IApplicationLaunchProviders.StartActionAsync(pluginId, ...)`,
не private provider DI/его БД/файлы. Host проверяет единственную регистрацию, project
ownership, effective disabled/dependencies и identity, повторяет availability перед
вызовом и требует точное совпадение ActionId/Component/ExpectedContract с декларацией.
Isolated proxy повторяет проверку на actual private provider под generation lease;
metadata, показанная раньше, не заменяет текущую авторизацию или contract check.

## Жизненный цикл и ограничения

Возвращённый IManagedApplicationProcess относится только к процессу **действия**,
не присваивает действующий процесс компонента. Его scope/provider/engine generation
удерживаются до Dispose; scoped reload ждёт, а не останавливает handle. Cleanup
выданного handle остаётся возможным после disable. Исключения private provider
отделяются до освобождения поколения по прежнему guarded outcome пути.

Callback сам по себе не обеспечивает идемпотентность. Source host сохраняет optional
`Action` в прежнем launch journal до callback, в отдельном host-generated `ComponentKey`
(`@` + hash компонента), не в fake service. Схема/исторические launch rows не меняются.
Только стабильный Managed target текущего runtime допускает параллельное действие;
запуск/неопределённость этого target конфликтуют, независимые API/nginx не блокируются.
Action handle никогда не подменяет launch handle/PID/порт/generation компонента.

## HTTP и UI (ITR-056–058)

Общий base: `/api/projects/{projectId}/worktree/application`.

- `GET ?directory=...`: `services[].actions[]` содержит id/title/description/contract,
  canRun/disabledReason и последнюю operation. Кнопка находится непосредственно рядом
  со Start/Stop в карточке объявленного компонента; имя проекта/компонента не hardcoded.
- `POST /components/actions/run`: `{directory, component, actionId, expectedContract,
  operationId, expectedProfileVersion, expectedBindingRevision}`. UUID сохраняется
  **до** отправки. Snapshot/владелец/binding/profile/metadata проверяются до callback.
  Тот же UUID с тем же intent читает результат, не запускает новую операцию.
- `GET /components/actions/{operationId}?directory=...`: исходная квитанция после
  lost ack/navigation/restart. 404 не доказывает отсутствие исполнения; нельзя
  автоматически повторять POST или заменять UUID. UI хранит original intent до сверки.
- `POST /components/actions/cancel`: `{directory, operationId}`. Отменяет только
  исходное действие с handle этого runtime, включая случай disable провайдера после
  запуска. Это не component Stop и не Stop-all. После потери ответа — GET того же UUID.

Operation: operationId/component/actionId/contract, State, UpdatedAt, ExitCode,
bounded Output/Error, CanCancel и адресная Decision. Reserved/Running/Cancelling — не
успех. Succeeded требует actual exit0 и cleanup; Failed — подтверждённый ненулевой
exit с cleanup, новый запуск — только явное решение после исправления. Cancelled —
подтверждённая отмена. Терминальный bounded audit сохраняется в Error с префиксом
`[component-action-result] `; чтение не приписывает handle следующему runtime.

Unknown/старый незавершённый intent сохраняют admission и AInbox; GET/ответ человека
не повторяют callback и не закрывают intent. **Action-specific recovery пока не
поддержан**: launch-manifest подтверждает другой вид эффектов, поэтому прежний
`/recovery/*` явно отказывает action. Для снятия такой блокировки нужен отдельный
согласованный action-recovery контракт и адресная проверка, не прямое редактирование
БД/смена binding/force-retry. UI показывает причину и запрос на отдельный разбор.

Для abandoned **launch**, не action, операторский срез ITR-063 отдельно поддерживает
реальное адресное подтверждение человека «Остановлен — закрыть учёт». Его может
передать оператор после кнопки в диалоге через прежние `/recovery/complete` и `/read`
с исходными directory/attemptId/expectedRevision/fingerprint/requestId и явным
`decision=confirm-stopped`. Это не автоматический recovery и не самостоятельное
согласие агента по отсутствию PID. Host повторно проверяет provider evidence/scope,
записывает отдельный AInbox purpose `application-stopped`, сохраняет старый ответ
и закрывает journal CAS без Start/Stop/rollback. Audit `[stopped-reconciliation]`
сохраняет оба request IDs и `externalEffectsVerified=false`,
`humanExternalEffectsAttestation=false`. Исходный pending/answered вопрос отменяется
только после journal commit как заменённое основание, с сохранением текста/истории.
Новый UI и постоянная auto-release policy этим backend срезом не добавлены.
Не переносить stop-confirmation на action Unknown, current-runtime callback или
другую попытку; после lost ACK читать тот же исходный body, включая decision.

Агенты получают общий action guide до работы через TaskApplicationAgentAccess и
WorkspaceAgentAccess при initial/continuation/restore. Guide описывает свежие
декларации, отдельную авторизацию, точный UUID и отсутствие recovery/fallback;
открытие UI или разрешение Start не разрешает rebuild. Регрессия проверяет фактические
переданные prompts, не только исходный текст.

SM UI-пересборка должна только собирать, не вызывать Start/Stop/restart UI/API/nginx,
не принимать cache-hit за выполнение явной rebuild команды и честно сообщать этапы.
Source provider1.0.4 исполняет package-owned `Run-UIBuild.ps1` через engine SDK,
пропускает cache-hit для явного rebuild, держит shared worktree fence и UI cache lease,
не меняет manifests live-компонентов. Во время clean/build ресурсы могут быть временно
недоступны; atomic swap не обещается. Source UI1.2.6 показывает progress/result/cancel/
отдельный журнал в карточке. Actual native proof использует три маленьких API, UI и
Docker nginx в собственном Git repo, не настоящий SM и не измерение его скорости.
