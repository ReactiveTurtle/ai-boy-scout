# Сессии · 0.2.2 (просмотр и создание пустого чата)

Общий opt-in плагин TodoGraph: список зарегистрированных сессий, состояния, каталог,
модель и постраничный просмотр native-переписки. Кнопка «Новая сессия» создаёт пустой
пользовательский чат с выбором проекта, существующего worktree, chat-модели и режима.
Обычные правила проекта/OpenCode сохраняются: нет blanket allow или deny-all override.
Название занимает отдельную строку во всю ширину формы; параметры расположены ниже,
по четыре на широком, по два на среднем и по одному на узком экране.
Создание не отправляет prompt, не запускает модель и не требует остановки workflow.
Отправка сообщений, остановка/продолжение и Telegram — отдельные следующие этапы.

Вход: «Сессии» в общем меню после явного подключения пакета. Список загружается
по 20 записей; поиск — только среди загруженных строк. Кнопки обновления перечитывают
снимок; фонового polling/подписки нет. Обновление списка начинает каталог с первой страницы.
История читается с начала по 30 сообщений, «Загрузить следующие сообщения» продолжает её.

Источник — `IChatSessionCatalog` независимого SessionManagement: только собственный
реестр ChatId, не все native-чаты, не поиск по заголовку или каталогу. Native IDs наружу
не выдаются. Старые/ручные чаты не присваиваются; удалённые/недоступные native-записи
сохраняются в списке с причиной. Статус — снимок native time.busy/time.idle/outcome,
не гарантия текущего выполнения. Без достаточных данных статус явно неизвестен.
При ошибке прежние данные остаются, повторное чтение — явная кнопка.

Transcript сохраняет типы событий. Native `user` называется «Входное сообщение»,
поскольку его мог отправить workflow, а не человек. Детали tool/reasoning/исходный JSON
раскрываются отдельно; текст/Markdown отображаются без исполнения native HTML.

## Контракт

Требуется host с `IChatSessionCatalog` и `IUserChatSessions` (additive SDK, не обещание старого ABI v1).
Runtime — isolated-v1 с явными host SessionManagement bridges. Private body DTO
использует plugin-owned generated JSON metadata; UI/API/данные и native permissions прежние.
Плагин ссылается только на ModuleContracts. Без этой host-возможности требуется
штатное обновление host, не чтение БД или прямой native обход.

- `GET /api/plugins/session-manager/chats?limit=20&offset=0` →
  `{items:[{chatId,title,directory,state,updatedAt,model,error}],nextOffset,observedAt}`.
  limit1..50, offset0..1000000, стабильный порядок ChatId; максимум4 native-чтения
  одновременно, до5секунд на запись. Это offset-пагинация, не транзакционный snapshot
  нескольких страниц: при одновременном создании обновите каталог; UI убирает дубли ChatId.
- `GET /api/plugins/session-manager/chats/<ChatId>/messages?limit=30&cursor=...`
  → прежний `{chatId,messages,nextCursor}`; неизвестный ChatId/native-отсутствие404,
  недоступность503, невалидные параметры400. Limit1..100, cursor до2048символов.

Пакет общий; проектные настройки не скрывают отдельные записи глобального реестра.
Не использовать эту страницу как проектный ACL или основание изменять workflow.
Глобальное отключение применяется после штатного перезапуска, история сохраняется.

### Создание (владелец — SessionManagement)

Плагин использует только ModuleContracts: выборки проектов/worktree проходят host-admission,
модели/native-create/реестр и durable RequestId принадлежат SessionManagement. Native API должен
подтверждать caller-supplied session ID; прямого fallback нет. Перед create повторно проверяются
проект, наличие/доступность worktree и включение плагина. Обязательная metadata создания включает
`ainbox.createdBy=todograph` и адрес запроса. Сессия с чужими ID/метками не присваивается.

Префикс API: `/api/plugins/session-manager/`:

- `GET creation-projects` → `[{id,name,available,reason}]`;
- `GET projects/{projectId}/creation-directories` → `[{directory,branch}]`;
- `GET projects/{projectId}/creation-models?directory=...` → `[{id,name,variants}]`;
- `POST projects/{projectId}/creations` с `{requestId,projectId,title,directory,model,variant}`;
- `GET projects/{projectId}/creations/{requestId}` — сохранённый результат;
- `POST projects/{projectId}/creations/{requestId}/check` — восстановление исходного запроса/доставки;
- `POST projects/{projectId}/creations/{requestId}/decision` с `{decisionId,option}`,
  где option — `retry|defer|cancel`, а decisionId — **текущий** адресный запрос AInbox.

Creation: `{requestId,projectId,state,title,directory,model,variant,chat,error,decisionId,decisionUndelivered}`;
state: `Pending|Waiting|Completed|Deferred|Cancelled`, chat: `{chatId,title,directory}` либо null.
Один RequestId закрепляется за неизменным вводом и одним server-generated native ID до side effect.
Повторы/перезапуск возвращают тот же результат; другой ввод с тем же RequestId отклоняется.
Ошибка переводит операцию в Waiting с адресным AInbox-выбором. Недоставленное обращение помечается
явно; retry заново проверяет предусловия, defer/cancel не создают новый чат и не удаляют возможный
чат после потерянного ответа. Старый decisionId не применяется к новому обращению.

Черновик/исходный запрос сохраняются в localStorage до POST. Загрузка проектов/worktree/моделей
локальная и независима от viewer. Переход к другому чату не отменяет серверную операцию, поздний
ответ не перехватывает выбор. При глобальном отключении восстановление остаётся в ожидании
доступности consumer; прямой native-путь не используется. Автоматические чаты остаются только
для просмотра: этой версией не добавляются управление, отправка сообщений или смена их прав.

Агентам эта форма не требуется для обычных task/review/workshop-сценариев: их прежние контракты
не меняются. Новый consumer обязан обращаться через IUserChatSessions, сохранять RequestId/ввод
и использовать адресные решения; native API/БД не являются альтернативным интерфейсом.

## Сборка и проверка

Из корня, под общей блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/SessionManagerSmoke/build-package.ps1; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/SessionManagerSmoke -- --browser }'
```

Пакет: `artifacts/session-manager-package/session-manager`. Сборка не устанавливает
его в пользовательское приложение: `Optional` намеренно исключён из bundled publish.
Явная установка нового общего ID — только после согласия, штатным updater с
`-PluginPackagePath` согласно `docs/todograph-plugins.md`. Для установленного 0.1.0 требуется
отдельно согласованное обновление по `docs/plugin-package-updates.md` с original previous-package,
expected version и сохранением данных/ownership/disabled. Не копировать DLL поверх
работающего приложения. Тесты загружают только собственную изолированную копию пакета.

Проверки создания и команда повторного запуска видимого Chrome: `tests/UserSessionCreationSmoke/README.md`.
