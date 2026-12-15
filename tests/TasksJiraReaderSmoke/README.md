# Tasks: bounded Jira assignment reader

Узкая проверка production JiraSource и его actual HTTP transport на собственном
loopback Kestrel. Проект компилирует перечисленные исходники владельца напрямую,
не копирует parser, не добавляет public API/InternalsVisibleTo ради тестов и не
подключает найденный executable plugin к работающему host. Используются только
framework dependencies. Секрет fixture вымышленный; пользовательский token/БД и
реальная Jira не читаются. Это не проверка установленного плагина или worker/UI.

Запуск из корня с новым каталогом evidence:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'dotnet run --project tests/TasksJiraReaderSmoke -- artifacts/tasks-plugin/jira-reader-my-check'
```

Исходный RED: отсутствуют JiraSource.Account/Assigned/Issue. Реализованные сценарии:

- Stable /myself key + canonical base URL, connection revision/observedAt. Rename
  username не меняет stable identity, одинаковый displayName не склеивает аккаунты.
- 51assignment/две страницы, server-clamped pages, confirmed empty и shrink total.
  JQL ровно `assignee = currentUser() ORDER BY id ASC`, без board/sprint/changelog.
- По known numeric issue ID читается actual assignee, в том числе другой/null,
  и обновлённый status. Это чтение, не доказательство durable tracking.
- Wrong pagination/progress/duplicates/foreign assignee/invalid schema/timestamps
  не превращаются в empty. Превышение cursor limit остаётся явно незавершённым.
- HTTP401/403/404/429/503 с отдельным upstream status; error body/secret не выводятся,
  redirect не исполняется, не-JSON/oversize/header/stream/self/issue bounds проверяются.
- Общий slot занят удержанным search: Account/Issue другого проекта, source-preview
  и прежний settings.Check получают JiraBusy, не доходят до fixture. После завершения,
  caller cancellation и client timeout слот доступен снова. Прежний15s whole-page
  deadline остаётся в production; отдельный15s timeout в этой fixture не выжидается.

## Жизненный цикл тестового сервера

`request-lifecycle.json` сохраняет ограниченные entered/exited события с route/mode,
не headers/body/query/token. При отклонении oversized body клиент уже освобождает
свой slot, а сервер может ещё завершать прежнюю отправку. Перед сменой fixture mode
ошибочный read ждёт observable fixture Idle, а не случайную задержку. JiraBusy так
не ждёт — намеренно удержанный search остаётся активным во время конкурирующих
вызовов. Это синхронизация проверки, не расширение лимита/timeout production и не
обещание синхронного завершения удалённого Jira request после client cancellation.

Исторический диагностический FAIL сохранён в
`artifacts/tasks-plugin/jira-reader-017-7d3e61bf-trace-1/request-lifecycle.json`:
двойной server frame возник при retirement oversize-self→oversize-issue, а не при
конкурирующих calls, которые уже получили JiraBusy. Его нельзя выдавать за PASS;
итоговые независимые прогоны и runtime regression фиксируются в ITR-017.

## Подтверждённый результат ITR-017

`artifacts/tasks-plugin/jira-reader-017-7d3e61bf-final-{1,2,3}/result.json`: три PASS,
MaximumActive1/Writes0/BadAuthorization0/Redirects0. Development-only package
`reader-only-017-7d3e61bf-02/tasks` дополнительно проверен actual private host:
`reader-regression-017-7d3e61bf-02/result.json` PASS, setup/DPAPI/старые snapshots/
restart/6collections. Этот пакет не установлен и не является baseline installed0.1.5.
Monitoring registry/worker/UI и real Jira search/issue compatibility ещё не доказаны.
