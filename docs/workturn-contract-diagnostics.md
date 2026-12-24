# Диагностика неподдержанного WorkTurn-контракта

## Владелец и границы

SessionManagement владеет чтением native-фактов. Плагин `development-chat 1.3.5`
только передаёт caller-bound GET через существующий контракт. Плагинная реализация
проверки чужой native schema нарушила бы эту границу. Новые API/DTO/права, библиотеки,
профили поддержки или способы подключения не добавляются.

После настоящего решения человека «Да, диагностика» согласован узкий этап:
диагностические коды, изолированные проверки, штатное host-only обновление и GET
существующих №24/16. Изменение правил допуска/совместимости, реальные intents/prompts,
ответы на permissions, повтор Unknown и OpenCode restart не входят в этот этап.

## Как читать результат

Исходные `Supported` predicates остаются неизменными. Только после их отказа
адаптер уточняет существующее поле `Code`:

- `InboxContract.*` — конкретная часть операции/list response;
- `InboxSchema.*` — набор вариантов, delivery либо известный вариант и его поле;
- `TerminalContract.*` — операция, selection, coverage либо response envelope;
- `TerminalSchema.<known-definition>.<known-field-or-shape>` — первая несовпавшая
  декларация фиксированного профиля и известное поле либо форма объекта.

Имена в кодах берутся только из исходного фиксированного профиля. Значения schema,
незнакомые ключи, сообщения, аргументы инструментов и исходные ошибки не возвращаются.
Диагностика не делает дополнительных native запросов, не создаёт ожидаемую schema
из живого сервера и не влияет на `Supported`. Возвращаются прежние NotSupported,
`Complete=false`, `Pending=null` и отсутствующая неподтверждённая boundary.

Код указывает **первое** несовпадение распознанной структуры. Он не доказывает,
что это единственное отличие, что endpoint отсутствует или что сервер следует
обновить. Изменения текстового описания тоже могут вызвать отказ строгого профиля;
ослабление такого сравнения не входит в диагностическую доработку.

## Повторяемая изолированная проверка

Из worktree до интеграции, затем из основной копии; через canonical verify wrapper:

```powershell
powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-стабильный-ID>' -Command '& ./tests/ExternalChatSessionsSmoke/verify-pending.ps1 -WorkTurn -UiPackagePath D:/Projects/boy-scout/artifacts/opencode-chat-header-1.3.4-dc4184e-20261214-r1/development-chat -Output artifacts/<new-workturn-private-output>; if ($LASTEXITCODE -eq 0) { & ./tests/ExternalChatSessionsSmoke/verify-pending.ps1 -UiPackagePath D:/Projects/boy-scout/artifacts/opencode-chat-header-1.3.4-dc4184e-20261214-r1/development-chat -Output artifacts/<new-pending-private-output> }'
```

Обе проверки используют собственные HTTP/DI/SQLite fixtures и **два отдельных новых
private-output**, не реальные сессии. Lifecycle-тест меняет manifest переданного пакета:
production/original package напрямую в selector передавать нельзя. Штатный wrapper
создаёт private backend и копирует из original только неизменяемый UI, не меняя original;
эти test-пакеты не устанавливаются. Матрица диагностики проверяет 12 несовпадений, точные коды,
неизменный fail-closed результат, отсутствие утечки provider marker/новых ключей и
дополнительных запросов; восстановленный известный профиль снова проходит.

Установленный результат и конкретные причины №24/16 фиксируются только после
штатного обновления и actual public GET, не выводятся из private fixture PASS.

## Выполненные private проверки — 23 декабря 2026

Исходная проверка `Supported` в обоих production файлах побуквенно совпала с
базой `79209d5` (нормализованы только окончания строк). Дополнительные classifiers
вызываются только после отказа этих predicates; пути G1/submit не менялись.

Штатная цепочка с двумя раздельными private-output завершилась:
WorkTurn **253 assertions PASS**, Pending **216 assertions PASS**, whitespace check PASS.
Receipt `4b80f903182b42f9b3ff4af9a0a2c066` — Completed/0. Это включает прежние
HTTP/identity/bounded-read/lifecycle checks, 12 новых диагностических случаев и
валидный recovery control. Никаких реальных native sends/сессий в этих fixtures нет.

Первая цепочка `d3cc4a96b7b8495cac2d2fb791459586` не является PASS: WorkTurn прошёл,
затем Pending отказал из-за версии входного package. Ошибка запуска: вместо private
output был передан release-output, чей manifest WorkTurn lifecycle изменил на 1.3.11.
Единственный изменённый manifest сохранён как evidence и восстановлен из чистого
tracked source с точным исходным SHA256; все 20 файлов release inventory совпали.
Installed package не менялся. Исходная Failed receipt сохранена; повтор выполнен
штатным wrapper в новых private-output, без изменений production code/tests ради PASS.

Evidence и команды:
`C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/workturn-diagnostics/`.

## Установленный результат — 23 декабря 2026, 14:20 UTC

Host-only обновление source `090e46df502d29d22f92bb4e4c6e7d711baa98b7` завершено
штатным updater, без замены пакетов. ProductVersion установленного AppHost —
`1.0.0+090e46df502d29d22f92bb4e4c6e7d711baa98b7`; пять проверенных host/SDK/
SessionManagement/UI-файлов совпали со staging. Health `ok`, public каталог без ошибок;
версии/ownership пакетов не изменились, `development-chat 1.3.5` включён для проекта.

Оригинальные операции текущего диагностического выпуска:

| Операция | Исходный ID | Итог |
| --- | --- | --- |
| Host deployment wrapper | `1f9ba9a2f4d040b3939505477e09c752` | Completed / 0 |
| Вложенная сборка/publication | `5d3dd2e79f0740dd8ea41a7b729ab386` | Completed / 0 |
| Адресный root restart admission | `a3dcff95-8018-4ea4-a2e7-c00281ea408c` | RestartPrepared до штатного Stop |
| Installed GET checks | `42c64f72032c4c7a80586f62b0b4049b` | Completed / 0 |

Под стабильным SessionId `queue-correction-release-a81c7e-92f6` выполнен один
новый host-only update в отдельно разрешённом диагностическом объёме. Это не retry
прежнего выпуска. Dispatcher/OpenCode/worker-сессии не перезапускались. Существующий
dispatcher PID `75736` пережил host update: canonical Running/свежий heartbeat/
Q3 source marker, три пустых слота, correction-записей нет.

Семь последовательных GET (health, каталоги, две существующие ссылки и их факты)
вернули HTTP 200. Обе исходные link/project/session/worktree identity подтвердились.
Фактические причины **первого** отказа для №24 и №16 одинаковы:

- `Pending.QueuedInput.Code = InboxContract.Description`;
- `Terminal.Code = TerminalContract.Description`.

Не совпали тексты `description` в OpenAPI inbox GET и message GET с фиксированным
профилем адаптера. Это не ошибка установки и не доказательство отсутствия endpoints.
Проверка отказала на описании **до** последующего сравнения selection/полного schema
closure: что это единственные отличия и семантика источника совместима, не доказано.
Фактические native descriptions/полная schema не экспортировались и не читались
агентом напрямую. Public online docs не подменяют фактический установленный контракт.

Для обеих задач по-прежнему `Complete=false`, aggregate pending `null`, queued-input
и terminal `NotSupported`. Вопросы/permissions наблюдались false, NativeState Idle,
но это не Ready. Реальные intents/admission/prompts, проверки native submit/CAS/Jobs,
SDK512 и UI не выполнялись. Следующий этап совместимости потребует отдельного решения;
игнорировать description, подхватить live schema как эталон или обновить OpenCode
автоматически эта диагностика не разрешает. Код и release record сохранены локально,
push не выполнялся.
