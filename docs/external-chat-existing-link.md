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

## Установлено и проверено — 25Dec2026

Host source `1db3166` установлен штатным host-only update: original
`2604ce5bb59f4465b3421aa7cf01e418`, build child
`90cc6f04b2c944449ee3ab02973b8c97` — Completed/0, leases Free; `/api/health=ok`.
Существующий global isolated DevelopmentChat обновлён 1.3.9→1.3.10 scoped operation
`c254a0ef-6a25-4726-803a-53af3ff97969`: Succeeded/Completed/Running1.3.10, без
повторного host restart. Original — прежний внешний prepared1.3.9, все20 файлов
сверены. Предыдущий ошибочно адресованный к transaction snapshot запрос
`f72028be-b09d-4ee7-945e-a7437ed23c63` остался Failed до подготовки; его не изменяли.
Новая операция выполнена только после отдельного адресного согласия человека.

Actual installed GET-only proof подтвердил точные original links №16/22, null для
отсутствующей ссылки, 400 для malformed ID и чужого каталога. Ожидающий input №22,
его revision и обе original wake/retry квитанции побайтно не изменились в JSON
сравнении; POST не выполнялся. Это **не** проверка автопродолжения, native CAS или UI.

Сохраняемый runner и результат вне удаляемых worktree:
`%LOCALAPPDATA%/Temp/opencode/queue-audit-20261221-a81c7e/queue-correction-release/verify-idle-existing-link-installed.ps1`
и `idle-existing-link-installed.json`. Runner read-only, повтор требует отдельного
нового имени proof (старый результат не перезаписывается) и invoke-verify со своим
SessionId. Host/DC receipt files и baseline proof сохранены рядом. Источники и
версии сохранены локально; публикация требует отдельного подтверждения точных
коммитов/remote/main и здесь не объявляется выполненной.
