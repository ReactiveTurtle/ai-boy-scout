# Read-only поиск существующей ссылки

`IExternalChatSessions.FindExistingAsync(consumer, projectId, directory, sessionId)`
возвращает `external-chat-existing-link-v1`: projectId, directory, sessionId,
nullable linkId и observedAt. Это точный поиск **уже существующей** consumer-bound
ссылки, не attach, выбор подключения, создание чата, preview или отправка.
Null означает отсутствие соответствующей ссылки, не разрешение создать её.

Публичный потребитель DevelopmentChat:

```text
GET /api/plugins/development-chat/projects/{projectId}/external/existing-link?directory={absoluteDirectory}&sessionId={originalSession}
```

Изолированный bridge закрепляет actual plugin consumer. Метод использует общий
read limiter SessionManagement (2 active / 16 waiting), deadline25s, host stop и
tracked drain. Доступ проекта/worktree проверяется до и после lookup; managed
coordinator sessions не подменяют существующий внешний чат. Поиск не читает native
provider и не меняет links, selection, messages, permissions или delivery receipts.
Directory сравнивается по прежнему owner key; соседний worktree не подставляется.

Ссылка — адрес, не admission. Перед продолжением нужны прежние typed Link/facts,
fresh Idle/pending guards и отдельно разрешённый conditional continuation. При
старом host default NotSupported; через API503 с требованием штатного обновления.
Отказ доступа не обходится чтением БД/файлов или native fallback.

Source host + DevelopmentChat1.3.10 проверены actual isolated HTTP/SQLite smoke:
`tests/ExternalChatSessionsSmoke/Program.cs` — missing/found, sibling directory,
недоступный worktree, malformed session, disabled consumer; прежние send/history/
restart/idempotency проверки также прошли. Evidence текущей сессии:
`artifacts/external-chat/a04688622a86475d8a25fddf84902da6/result.json`.
Это private runtime proof, не утверждение installed готовности; установка и
операционная проверка работающего экземпляра фиксируются отдельно.

Связанный queue consumer не получает разрешение на отправку из найденного linkId.
Его отдельный owner-контракт описан в `docs/opencode-wishes.md`; native Idle event,
lookup, pending facts, admission и original delivery receipt — разные свидетельства.
