# Подключение существующей сессии OpenCode

## Pending facts (backend/operator-only, source1.3.5)

### WorkTurn facts — read-only additive slice

Защищённый private fixture нового `WorkTurnFactsAsync` / isolated GET:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command '& ./tests/ExternalChatSessionsSmoke/verify-pending.ps1 -WorkTurn -UiPackagePath D:/Projects/boy-scout/artifacts/opencode-chat-header-1.3.4-dc4184e-20261214-r1/development-chat -Output artifacts/<new-private-output>'
```

Inspection (детализация1.3.7 установлена и отдельно проверена public GET):
`verify-pending.ps1 -ContractInspection` создаёт отдельный private
output и запускает `--contract-inspection`. Передать `CONTRACT_INSPECTION_OPENAPI_FIXTURE`
с pinned публичным документом; не live URL. Не устанавливать fixture. DTO/границы и
недоступность — `docs/workturn-contract-inspection.md`. Это не WorkTurn факты/Ready.
Source1.3.7 matrix дополнительно проверяет только6фиксированных mismatch roots,
expected/actual metadata, structural/annotation-only labels, явные redaction/limits,
owner rejection и6collections с nonempty деталями. `--contract-inspection-old-consumer`
принимает **копию** original immutable1.3.6 package и проверяет старый generated JSON
на новом host. Старый JSON без NodeDetails не означает отсутствие различий.

Source-only227 compatibility: `--compatibility-227` — owned adapter/HTTP GET-only
profile/body/identity/receipt matrix; `--continuation-227 <private-packages>` — прежний
G1 fixture на independent observed227 schema (только simulated owned POST, не native
пользовательская сессия). Нужны pinned `CONTINUATION_OPENAPI_FIXTURE` и
`OPENCODE_227_METADATA_FIXTURE`; hashes/границы — `docs/opencode-227-compatibility.md`.
Для old public G1 по-прежнему использовать `--continuation`. Разные новые outputs;
копию immutable production consumer разрешено мутировать lifecycle, оригинал — нет.

267: `--compatibility-267`, `--continuation-267 <private-packages>` и общая защищённая
цепочка `verify-compatibility267.ps1`. Точные pinned fixtures, дополнительный public
документ и границы — [opencode-267-compatibility](../../docs/opencode-267-compatibility.md).
`OPENCODE_267_METADATA_FIXTURE` — saved bounded owner report, не live URL; profile
никогда не строится из этого файла в production. Никаких реальных wake/POST/нового child.

Selector `--workturn` вызывает WorkTurnFactsChecks. Для сохранённого публичного
OpenAPI задайте `WORKTURN_FACTS_OPENAPI_FIXTURE`; его байты проверяются по pinned
SHA256. Default generated fixture получает независимый `workturn-schema-golden.json`
(49 definitions + route/envelope) из публичного snapshot, НЕ production constants.
Production profile — отдельно скомпилированный fixed data snapshot в
NativeWorkTurnFacts.Profile.cs, не runtime чтение fixture-файла.

Сценарий проверяет actual owned HTTP → owner → bound private GET/STJ JSON,
49 missing/redefined-reference cases, body/HTTP coverage, newest-prefix stability,
pending3, shared mixed-API2/16 budget/cancellation/25s/drain, legacy host/provider
default unsupported с нулём legacy calls и6 actual collected development-chat-feature
generations. UI из прежнего1.3.4 — только private manifest placeholder; это не
production-installable пакет. Старый consumer regression выполняется отдельно.
Нет live provider/16/24/permission/AInbox/Send/Check вызовов нового reader.
Complete не admission; typed boundary не связывает original input/task/command.
Failed/interrupted не означают успех или разрешение retry. Full SDK512KiB и nativeJobs
этими fixtures не доказываются; known Workshop blocker не нужно повторять.

Correction2: `identity-schema-golden.json` — отдельный публичный snapshot20-definition
Session.Info closure из официального V2 OpenAPI (полный документ SHA256 записан внутри).
Generated fixture теперь содержит реальные определения и обязательные native поля,
не только dangling `$ref`. Production constants НЕ служат oracle теста. Для независимой
сверки задайте `PENDING_FACTS_IDENTITY_SCHEMA_GOLDEN` на сохранённый официальный
`official-v2-openapi.json`; проверяются его SHA256 и все20 snapshot definitions.
Исходный отрицательный frozen schema/repro не перезаписывается.

`PENDING_FACTS_IDENTITY_SCHEMA_ONLY=1` запускает начальный schema/body/DIM matrix,
сохраняя `identity-schema-result.json`. Все исходные10 schema cases сохранены и
выполняются также в полных suites; дополнительные ref-target/time/location cases,
before/after contradictory-body cases и default legacy identity DIM проверяются явно.
DIM обязан дать NotSupported без legacy ReadAsync/transport; actual service response
остаётся incomplete/null без detached identity. Optional parentID/metadata absence
под полным известным schema — положительный кейс, не обязательное заполнение.
Для полного suite снимите IDENTITY_SCHEMA_ONLY и COVERAGE_ONLY; оба matrix остаются
частью полного сценария с прежними HTTP coverage, limiter, deadline/drain и6collections.

Correction1: существующая19-case HTTP coverage matrix сохранена (206 и200 с
Content-Range/Link/cursor/continuation/total для каждого списка,206OpenAPI).
Дополнительно проверяются неожиданные2xx, malformed coverage headers, обычный
extension header/non-pagination Link, `responses.200.headers` в установленной
fixture-схеме (без фактического header), разрешённый альтернативный206, а также
реальные owner-adapter before/after identity HTTP-reads с partial status/headers.
Не используется live provider, его registration/token/DB или legacy native fallback.
`PENDING_FACTS_COVERAGE_ONLY=1` запускает только этот начальный matrix и сохраняет
`coverage-result.json`; не выдавайте его за полный suite/lifecycle результат.
Полный suite без этого флага по-прежнему включает dedicated6collections и drain.

Из task worktree, через один invoke-verify со своим стабильным SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/ExternalChatSessionsSmoke/verify-pending.ps1 -UiPackagePath D:/Projects/boy-scout/artifacts/opencode-chat-header-1.3.4-dc4184e-20261214-r1/development-chat -Output artifacts/pending-api-r2'
```

Используйте отсутствующий собственный output. Это dedicated actual isolated
development-chat-feature API fixture: production bridge/JSON/SessionManagement/SQLite
и настоящий loopback HTTP адаптера с controlled OpenAPI/list responses; UI assets
берутся неизменёнными из указанного external original1.3.4, поскольку manifest требует
их наличия; UI не собирается/не проверяется. Это PRIVATE API fixture, не готовый
production-пакет1.3.5. Не generic bounded workshop verifier и не доказательство
6collections/reload или installed native. Ни пакет, ни host не устанавливаются.
Новые ссылки создаются только в собственной временной fixture SQLite; рабочие
пользовательские links, AInbox и native provider вообще не используются.

`PendingFactsChecks.cs`: полный пустой/три pending, формы без state,4inbox kinds/
оба delivery modes, нераскрытие содержимого, один отказ с сохранением соседей,
schema selection/pagination/unknown kind/foreign item, unknown/known native state,
disabled/cross consumer/project/link/child/managed/moved identity, shared2/16 budget,
отмена/deadline25сек/освобождение slots, shutdown drain фактического I/O и независимость read от command gate. Result JSON содержит
фактические assertions и `installedNativeVerified=false`. Непокрытые6collections,
old immutable consumer совместимость и operational
installed schema перечисляются отдельно в handoff до объявления готовности.

Для old immutable1.3.4 consumer на новом host допустим прежний backend-сценарий
с `-ExistingPackage` (без `-Browser`); pending GET старый пакет не обязан иметь.
Новый suite — `--pending`, прежний regression — обычный запуск. Не вызывайте
`--native`: это отдельный opt-in с model call, не часть read-only проверки.

Из корня `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/ExternalChatSessionsSmoke/verify.ps1 -Browser'
```

`verify.ps1` готовит новый собственный пакет `development-chat` и запускает actual
isolated host/HTTP/SQLite с controlled native/AInbox adapters. Ничего не устанавливает
в приложение пользователя и не отправляет сообщения в его сессии. Host-проверки,
ссылка, durable sends, restart и реальный plugin bridge исполняются без подмены.

Для Playwright можно заранее задать `PLAYWRIGHT_MODULE` — полный путь к установленному
`playwright/index.mjs`; текущий fallback в `verify.ps1` — фактически найденная локальная
библиотека. Только видимый Google Chrome, `--start-maximized`, `viewport:null`.
Текущий сценарий проверяет только реальное развёрнутое окно ОС. Числовой viewport,
resize/CDP window bounds, narrow и125% автоматически не выполняются.

Для диагностики зависания automation-start до первого документа предусмотрен явный
`-NormalChrome`: скрипт запускает обычный установленный Google Chrome с собственным
профилем и `--start-maximized`, затем подключает Playwright по локальному CDP и
создаёт контекст с `viewport:null`. Это не headless и не другой браузер; профиль
пользователя не используется. Не включается автоматически после ошибки.
`-ExistingPackage <каталог-пакетов>` повторяет fixture на уже собранном неизменяемом
пакете без его пересборки. При новом production-коде готовьте новый output.

Сценарий: неизвестный/чужой/служебный ID, preview/явное attach без native create,
прежняя история, прямой prompt без координатора, duplicate/concurrent/lost-response,
scope/disabled/idle/recheck, restart без повторной отправки, AInbox адресный
retry/defer/cancel/недоставленный запрос, native read-only permission, независимые
фоновые чтения, ошибки/черновик/прежний диалог/reload, сообщения другого клиента,
durable-настройка/новый browser context, maximized UI/типографика. В1.3.0 browser
запускает этот native-сценарий, не прежнее принудительное преобразование координатора.

В1.3.2 browser.mjs дополнительно проверяет flat-оформление, реальные имена name и
legacy tool, неизвестный статус, completed+metadata.error, полный Markdown/список/
таблицу/безопасный code block и размеры16/14px. Сохраняет external-chat-flat-tools.png
и external-chat-flat-markdown.png. Эти assertions не считаются выполненными по сборке.

Read-only просмотр **уже подключённой** переписки установленного пакета:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/ExternalChatSessionsSmoke/installed-feed.mjs <project-uuid> <absolute-worktree-root> 1.3.4 --basic-header'
```

Скрипт не подключает сессии, не отправляет prompts/permission replies; блокирует
non-read API в Chrome и сверяет прежнюю связь после просмотра. Использует обычный
видимый Google Chrome с собственным профилем, --start-maximized и viewport:null.
Результаты/PNG — artifacts/external-chat/installed-feed-<timestamp>.

Версия1.3.3 дополнительно проверяет компактный single header (высота<=96px при
настоящем maximized окне), отсутствие постоянных ID/paths/provenance, сохранение
History/fullscreen actions, Settings с текущими ID/обоими путями, возврат без потери
локального тестового черновика. Controlled GET route fixtures проверяют presentation
Running/Archived и read error/recovery с last-good временем; реальная сессия не
запускается/не архивируется. Параметры подключения и actual история не подменяются;
после fixtures берётся настоящий GET. Новые screenshots: native-header-compact.png,
native-header-settings.png, native-header-read-error.png. No non-read API guard прежний.

1.3.4 добавляет сохранность незавершённого ID кандидата при Settings/back/settings.
`--basic-header` задаёт отдельный scope результата: только actual installed feed/header/
settings без live rendering fixtures; не утверждает, что Running/Archived/error сценарии
прошли на настоящей рабочей сессии. Эти же presentation states проверяются полным
изолированным browser.mjs с тем же пакетом. Full live режим по-прежнему доступен без
флага; его прежний failure не превращается в PASS. header-result.json сохраняет
независимое успешное прохождение шапки/настроек до последующих дополнительных шагов.
Это actual installed UI, в отличие от controlled browser.mjs fixture. Скриншоты
нужно фактически просмотреть; наличие файла не заменяет визуальное саморевью.

После проверки reply/tool/error скрипт может прочитать до3 предыдущих страниц
обычной кнопкой UI, чтобы проверить incoming block. Если его нет в этом окне истории,
inputGeometry остаётся null — входящий стиль не считается проверенным.
Явная переменная EXTERNAL_CHAT_OWNED_CHROME_OUTPUT позволяет повторно подключиться
к **этому сценарию принадлежащему** уже готовому Chrome из installed-feed-*.
Проверяются own output prefix и UUID DevToolsActivePort; это не автоматический fallback
и не подключение к пользовательскому профилю. Без переменной запускается собственный
обычный Chrome как раньше. Первопричину startup CDP timeout этот режим не исправляет.

Source1.3.1 дополнительно проверяет main→worktree и worktree→main одного проекта,
обе idle/scope-проверки, изменение native-каталога во время admission, потерю доступа
к исходному корню/чужой проект и неизменность native model/permissions/location.
Browser открывает feature-worktree с main-сессией и сверяет оба явно подписанных
каталога в preview и подключённом чате. Это controlled host context; actual Git
membership проверяется installed readonly preview через настоящие host-контракты.

`Program.cs`, `Fixtures.cs`, `browser.mjs` — сохраняемый сценарий; результаты/PNG:
`artifacts/external-chat/<run-id>/`. Controlled fixtures не доказывают live OpenCode,
настоящую доставку Telegram или обновление приложения. Native/AInbox production и
installed host проверяются отдельно, не выдаются за результат этих fixtures.

Для AInbox origin-independent permissions отдельный local-HTTP unit/analysis replay:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& C:/Users/denis.aktuganov/Desktop/AInbox/scripts/verify-external-permissions.ps1'
```

Не использует PostgreSQL, настоящую модель или Telegram. Opt-in PostgreSQL/live tests
не запускать без отдельного согласия.

## Opt-in actual native и установленный интерфейс

Только после согласия на **один** короткий model call в собственной временной сессии:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --configuration Release --project tests/ExternalChatSessionsSmoke -- --native <точный-source-session-id>'
```

Из source session читается только выбранная модель; prompt ей не отправляется.
Фикстура создаёт отдельную внешнюю deny-all сессию в собственном Temp-каталоге,
через SessionManagement подключает её, проверяет actual HTTP API AInbox для внешнего
чата и выполняет один короткий prompt/reply. Точный RequestId повторно читается без
второго ввода/вызова модели; provenance/model/permissions не меняются. После
подтверждённого idle удаляется только доказанная собственная сессия. При неизвестном
исходе она сохраняется для адресного разбора; не запускать новый тест вслепую.
Evidence — `artifacts/external-chat/native-<id>/`.

После штатного обновления пакета1.3.0, installed readonly (host не перезапускается):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/ExternalChatSessionsSmoke/installed-browser.mjs <точный-session-id-этого-worktree>'
```

Скрипт использует уже зарегистрированный/включённый текущий проект. Проверяет новый
пакет и preview реальной сессии в работающем host/видимом развёрнутом Chrome;
**не нажимает attach, не отправляет prompt и не пишет в API**. Локальное browser
состояние отдельного Playwright-контекста не заменяет профиль пользователя.
PNG/JSON — `artifacts/external-chat/installed-<timestamp>/`.
Явный обычный запуск Chrome/CDP доступен тем же скриптом с дополнительным
`--normal-chrome` после session ID; headless или другой браузер не используются.
Скрипт дополнительно переводит на кнопку подключения фокус без нажатия и проверяет
её нахождение внутри реального окна. Кадр `installed-preview-confirm.png` сохраняется
отдельно; наличие кнопки в DOM не считается доказательством доступности. Non-read
API-запросы блокируются route guard, attempted writes и page errors проверяются.

Для installed1.3.1 можно передать `TODOGRAPH_PROJECT_ID` и `TODOGRAPH_WORKTREE`;
скрипт проверяет точный существующий проект/worktree, ничего не регистрирует.
Source session ID остаётся обязательным argv; preview возвращает оба каталога.
`verify-worktree-installed.ps1 -ProjectId ... -Directory ... -NativeSessionId ...`
сохраняет параметры запуска вне production. Опциональные `-ApiOnly
-ExpectDifferentDirectories` проверяют только API и явное различие контекстов,
не открывают Chrome и не заменяют его проверку. `api-preview.json` сохраняется
до запуска браузера, чтобы не терять независимое API evidence при navigation failure.

1.3.1 опубликован11.12 по отдельному решению пользователя с непроверенным UI:
actual main→feature-worktree API PASS — `artifacts/external-chat/installed-native-1796990342038/api-preview.json`.
Chrome navigation blocked, PNG1.3.1 не получен; это не полный UI PASS. Подробный точный
API-only command и текущие ограничения — ITR-012 attach-existing-opencode-chat.

Проверенный пакет1.3.0 установлен11.12.2026 scoped Update
`cfde5973-1454-46da-8a8b-87945717f96b`, без host restart. Controlled runtime evidence:
`artifacts/external-chat/0f7b79c051364c1b873250885f818264/`. Installed readonly preview:
`artifacts/external-chat/installed-native-1796983527143/`; без attach/prompts/API writes.
# Conditional continuation G1 (private operator/backend fixture)

`verify-pending.ps1 -Continuation` builds a NEW private development-chat output and runs
`--continuation`. Requires `CONTINUATION_OPENAPI_FIXTURE` pointing to the pinned saved public
OpenAPI bytes, NOT a live URL. Use the existing immutable1.3.4 UI only as private manifest placeholder.
All build/test/migrate/run steps MUST run inside `scripts/invoke-verify.ps1` with own stable SessionId.
Never reuse an output, install these private packages, or use `--native` for this verification.

The focused fixture exercises actual owned HTTP → owner → bound isolated POST/GET/generated JSON,
previous populated-schema migration plus fresh Migrate, strict expected boundary and original native ID,
no late discovery/reconnection, exact ACK/Unknown/pure receipt/idempotency and legacy/adoption fences,
separate original phase and monotonic ACK witness, finite command admission and private generation collections.
Faults/cancellation apply ONLY to owned fixture hosts/SQLite; SafeBackend/OwnedTransport refuse native
session/service creation or shared registration/provider fallback. This is not installed/native CAS,
real16/24 admission, Windows nativeJobs, full SDK512KiB delivery or a queue implementation.
Actual counts/reached/unreached/fault coverage MUST come from each run's result/assertions/evidence;
presence of this harness is not PASS. Follow focused with WorkTurn228/229/Pending217x2,
immutable1.3.4, Wishes build and targeted guidance under the protected fail-fast chain as applicable.
