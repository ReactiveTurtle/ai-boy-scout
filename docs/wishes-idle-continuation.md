# Canonical owner: guarded Idle continuation

Source capability: `idleContinuation=wish-idle-continuation-v1`. Источник событий —
OpenCode wishes0.4.0; владелец admission/журнала — существующий `scripts/wishes.ps1`.
Source не означает применение плагина или функций к живому dispatcher.

```powershell
./scripts/wishes.ps1 continue-idle -Id N -Session <original> -ExpectedHistoryCount <freshCount> -ExpectedRevision <HistoryContinuity.revision> -Json
./scripts/wishes.ps1 continuation-status -Id N -Session <original> -RequestId <originalUuid> -Json
```

Первая операция допускает только active original task с подтверждёнными
worktree/branch/history/slot, без Block/WaitReturnState/pending correction,
неизвестной прежней доставки или нетерминальной ресурсной команды. Проверяются
original terminal receipts/leases, не только исчезновение PID. Waiting, blocked,
deferred, cancelled и done не возобновляются. Policy resolution Unknown не даёт
автоматического допуска. CAS/guards повторяются после чтений, HTTP не держит
registry.lock. Caller не передаёт URL, text, binding, Ready или новое разрешение.

Проект и уже существующая точная ссылка обнаруживаются read-only через локальные
публичные API TodoGraph/SessionManagement (`external-chat-existing-link-v1`). Null
требует подключения существующего чата, не attach/native fallback. Typed Link/facts
должны подтвердить identity, fresh успешный Idle stop и отсутствие
questions/permissions/queued input. Служебный текст не ответ и не согласие человека:
продолжить уже разрешённое либо штатно wait и задать недостающий question.

`IdleContinuations` сохраняет immutable original UUID/address/text/boundary/hash и
Sending **до** единственного conditional POST. Только победитель записи отправляет.
Потерянный/невалидный ответ — Unknown с сохранённым слотом и запретом legacy
mutators. Все дальнейшие обращения используют pure original receipt GET; новый
POST/UUID не допускается. Sent — acceptance, не выполнение. NotSent требует
адресного решения; автоматический retry не реализован. Без реального owner history
progress новый ответ на напоминание не образует self-nudge loop. Лимит64 записей,
старые receipts и History не очищаются/не переписываются.

Обновлённый WatchWish сохраняет original dependency-delivery reconciliation, но
больше не создаёт native Idle nudge или искусственное human waiting. Загрузка этой
функции в живой singleton dispatcher — отдельно разрешённый Info/Stop/Start без
остановки workers. Новый polling/watchdog не создаётся.

Проверены собственные queue/transport fixtures (63 assertions), прежний Q2
(77), Q3 (26/nine scenarios), transition guards (196 отказов). Это не installed
проверка и не доказательство выполнения чужих задач. Повторный запуск — через
invoke-verify со своим SessionId и **новым** Output, например
`tests/wishes-idle-continuation-smoke.ps1 -Output artifacts/idle-new-check`.
