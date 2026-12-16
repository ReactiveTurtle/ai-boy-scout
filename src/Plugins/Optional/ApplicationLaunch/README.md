# Запуск приложений — общий пакет

## 1.3.3 — краткие статусы до открытия панели (требуется новый host)

Вначале обновляется host, затем `application-launch`. В списке и toolbar для каждого
адреса используется `GET /api/projects/{projectId}/worktree/application/indicators?directory=…`.
Это состояние учёта запусков по пути, не проверка регистрации Git и не разрешение
на действие. Ответ: `directory`, `observedAt`, `launchPresentation`, `services[]`
с `name`, `state`, `actions[{id,state}]`. Нет команд, PID, вывода, прав или идентификаторов
операций. Сведения о неподтверждённых запусках остаются Unknown. Снимок хранится
в памяти host до двух секунд (128 записей); проверка провайдера предшествует выдаче.
Опрос активных карточек раз в три секунды; у API и клиента не более трёх активных
чтений индикаторов, до 48 ожидающих. Ошибка сохраняет последние данные с предупреждением.
Открытие панели загружает полный статус с проверками Git. Командные проверки и
инструкции агентам прежние: только полный статус используется для управления.

Повторить на изолированном экземпляре в Chrome, указав подготовленный пакет:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'pwsh -NoProfile -File tests/LaunchProviderRuntimeSmoke/run-indicators.ps1 -Package artifacts/fast-indicators-8a3c91-r1/application-launch'
```

## Текущий UI1.3.2 — индикаторы и popover

По прямому выбору пользователя ITR-012/013 вместо строки controls на карточке —
группа точек в repository.row-tags рядом с размером, без счётчика/«Проверено».
Фиксированный порядок и infrastructure принадлежат launchPresentation manifest
реального включённого провайдера; в generic renderer нет SM/service ID условий.
Native title точки содержит имя/состояние; доступное имя native button-группы
перечисляет все статусы. Enter/Space/клик открывают non-modal native popover,
Escape/«Закрыть» возвращают фокус, внешний клик закрывает без перехвата фокуса.
При инфраструктурной/общей проблеме рядом отдельный warning — не ложная остановка.

Popover сохраняет прежний owner renderer controls/check/declared build/ошибок
и реальные подтверждённые timestamps («Статусы на»). Не журнал/техническое окно
и не новая вкладка. Открытие не создаёт запрос запуска, закрытие не останавливает
backend/не сбрасывает UUID. Native top layer/Floating UI не меняют layout строки;
observer cleanup идёт при close/scope change/unmount. Повторный запуск Unknown
по-прежнему запрещён. Неполные данные/ошибка чтения не становятся stopped/нулём.

Остановлен — серое кольцо, Running — зелёный, Starting — янтарная пульсация;
Reserved/очередь — без пульса, ошибка — красный с крестиком, build Running — синий
с отметкой, Unknown — вопросительное кольцо. Reduced-motion отключает пульс.
Отсутствующее объявленное имя остаётся Unknown на прежней позиции. Необъявленные
компоненты не теряются: warning и управление в popover. Без декларации показывается
известный состав без угадывания ролей. Profile/binding/admission/ownership/disabled
не ослабляются. Нового engine/API запуска/реестра/dependency нет.

UI-only1.3.0 использует прежний backend1.2.23, но смена contribution требует full
updater; host получает согласованный общий контракт manifest/status. Metadata-only
SM1.0.7.1 отдельно сохраняет байты backend1.0.7, не публикует pending source1.0.8.
1.3.1 дополнительно поставляет MIT license texts Floating UI; его JS/backend
побайтно1.3.0.1.3.2 по уточнению пользователя добавляет1px контур самой clickable
группы точек, сохраняя28px/прежние команды. Тени и декор из image-концепта
не применялись. Контуры отдельных точек, кнопок и popover также сохранены.
Правила/сохраняемые проверки — docs/ui-patterns.md и tests/LaunchProviderRuntimeSmoke.

## Предыдущий UI1.2.23 — компактная панель запуска и сборка Web

ITR-011: имя/значимый статус/управление в одной строке. Обычное «Не запущен»
убрано, когда уже есть Start; Unknown/ошибка/ход команды сохраняются. У Unknown
вместо недоступного Start — «Проверить» (UI-003). Это только GET управления и
публичных наблюдений, single-flight; никакого нового UUID/сброса попытки/replay.
Ручная проверка показывает busy/result, фоновое обновление не меняет этот индикатор.
При неизменившемся Unknown выводится причина владельца, блокировка сохраняется.
Проверка не обещает исправление попытки прежнего runtime. Работающий процесс и
независимая build action по-прежнему имеют разные состояния. Другие плагины и
геометрия карточки worktree не меняются. Ни native provider, ни permissions не
расширяются; инструкции агентов/API прежние — добавлен только пользовательский UI.

По уточнению ITR-009 убраны «Журнал и инструменты», окно подробностей и длинные
runtime notes/квитанции. В списке и toolbar остаются короткие статусы сервисов,
Start/exact Stop; объявленная провайдером операция «Пересобрать UI» доступна рядом
с Web. Пакет читает actions, не угадывает компонент по имени и не зашивает SM-ID.
Сборка не является Start/Restart; API/UI/nginx сами не запускаются.

ActionCommands сохраняет UUID ДО POST, повторно проверяет профиль/binding/contract,
сверяет исходную квитанцию без replay. Active/Unknown/pending блокируют повтор и
конфликтующие кнопки того же сервиса, не соседние компоненты. Queued отличается от
Running, результат/ошибка отображаются коротко; диагностика и учёт остаются у
прежних владельцев. Полные причины доступны в описании/tooltip статуса, не отдельной
панели. Reconcile действий single-flight/sequential, без fan-out всей коллекции.

Backend/permissions/contributions и durable данные прежние; поставка UI-only scoped,
без restart host. Ни реальные SM команды, ни сборки рабочих приложений не входят
в UI-проверку. Исторический dialog ниже больше не доступный пользовательский путь.

Общий managed Windows engine и компактная строка запуска зарегистрированного worktree. Провайдер
выбирается для проекта; проектные скрипты/политика остаются в отдельном provider-пакете.
Start/Status/exact-instance Stop и durable admission принадлежат host.
Обращения запуска полностью удалены: нет AInbox publish/read/reply, setup requests,
decision/recovery API, форм ответов, их polling или зависимости cleanup от Inbox.
Ошибки остаются ошибками с журналом/UUID и проверкой состояния. Unknown не выдаётся
за stopped и не разрешает слепой повтор. Прежняя история внешнего AInbox не удаляется.
Задача TodoGraph и процесс разработки не требуются. Пакет явно использует isolated-v1;
это не sandbox. Состояние совместимого updater — docs/plugin-local-maintenance.md.

## Компактная карточка без вкладки (source1.2.17–18 / ITR-007)

Отдельная worktree-вкладка «Запуск» удалена из manifest, ссылка «Запуск и диагностика»
не выводится. Действия доступны в списке worktree и toolbar: сервисы/статусы/Start
или exact Stop; справа «Проверено» и кнопка «Журнал и инструменты». Время — прежние
успешные server confirmations, не локальный таймер. Полная дата доступна в title
и datetime. Ошибки и причины ограничений не скрываются в окне подробностей.

Кнопка открывает существующий полный renderer в native dialog: вывод сервисов,
PID/порты, история этапов, действия разработчика, исходные UUID и legacy composition
сохраняются. Enter открывает, Escape/«Закрыть» закрывают и возвращают фокус.
Закрытие удаляет renderer/его timers; серверную операцию не отменяет. Смена worktree
закрывает окно, чтобы не показывать другой объект под старым заголовком.

Backend/API/Start/Stop/ownership/disabled не меняются. Удаление contribution требует
полного штатного updater с restart, не compatible scoped update или ручной замены.
Проверка/повтор — tests/LaunchProviderRuntimeSmoke/compact-card-installed.mjs и README;
статус публикации — unified-service-management-launch/ITR-007. Старые разделы ниже,
упоминающие вкладку/legacy обращения, описывают исторические версии, не новый UI.

## Подготовка без установки

Из корня репозитория под общей блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command '& ./src/Plugins/Optional/ApplicationLaunch/build.ps1 -Configuration Release -Output artifacts/application-launch-prepared'
```

Результат `artifacts/application-launch-prepared/application-launch/` содержит DLL,
manifest, `ui/main.js`, notices и лицензии Lit. Одного `dotnet publish` для новой
UI-contribution недостаточно. Установка/обновление работающего1.1.0 требует отдельного
явного решения и штатного package updater; не копировать DLL/manifest/JS вручную.
Обычный host/UI update не устанавливает этот optional-пакет. Root-DI engine не переводить
на isolated-v1 ради scoped-maintenance.

## UI и ограничения

### Недоступный путь в строке worktree (UI установлен в1.2.12)

Summary учитывает `context.tree.available/exists` и optional `prunable`: сразу
показывает недоступность пути и запрещает Start, даже если последний management
ответ ещё содержал canStart=true. Это подсказка UI, не замена host preflight.
Неизвестный ранее запуск не объявляется остановленным: видимое «Проверить процессы»
читает прежний management endpoint. Пустая недоступная строка не начинает его
обычный автоопрос; известные PID/Stop/переходные или Unknown состояния, адресные
решения, pending команды/действия и active наблюдения сохраняют чтение. Exact Stop,
квитанции и последние успешные данные/время не удаляются вместе с путём.
Восстановление пути в каталоге возвращает обычную загрузку без нового разрешения
или повторной отправки Start. Ошибка чтения сама по себе не доказывает недоступность
пути;15с deadline не изменён. При отсутствии tree (toolbar) остаётся прежний путь.

Проверки/статус — worktree-catalog-compact ITR-011 и `tests/WorktreeCatalogSmoke/README.md`.
Node lifecycle/renderer/commands PASS;1.2.12 штатно установлена с exact backend1.2.9,
менялись лишь manifest/UI, host не перезапускался. Visible Chrome blocked до загрузки
приложения на CDP attach. Установка не доказывает внешний вид или устранение всех
таймаутов. Clean original следующего обновления:
`artifacts/worktree-unavailable/release-launch-dc416b-r1/application-launch`.

### Единая строка проверок (исторический срез source1.2.16)

В списке worktree и toolbar больше нет отдельной compact-секции «Подключаем
наблюдения». Один начальный индикатор «Проверяем состояние приложений» заменяется
первыми готовыми компонентами; остальные первые чтения отмечаются локально в той
же строке. Обычное фоновое чтение не возвращает loader. Ошибки чтений объединены
в один `tg-alert` с «Повторить проверку» (GET управления и discovery, без Start/Stop).
Последние успешные времена обоих источников показываются одним диапазоном
«Проверено», без подмены временем каталога или браузера. Подробности источников
остаются во вкладке «Запуск». Unnamed/неподтверждённые записи не скрываются.

34 адресных unit-теста и actual renderer/controller `one-launch-summary.mjs` PASS;
это не визуальная проверка. Статус установки/Chrome и evidence — ITR-006 задачи
unified-service-management-launch. Новый agent API/SDK/permissions не добавлен.

### Низкая полоса приложений (исторический срез source1.2.11/UI1.2.12)

Список worktree и toolbar используют компактный общий renderer: без пяти вложенных
панелей; имя/короткий статус/одно применимое подписанное действие. Для работающего
управляемого экземпляра — exact Stop, для доступного нового запуска — Start, для
Unknown без доступного handle — переход к уже видимому inline решению. Одинаковые
причины объединяются с именами компонентов, не прячутся в раскрытия/tooltip. Источник
и управляемый учёт различимы; observed UUID не становится правом Stop.

Metadata источника показывает диапазон действительных server confirmation times,
не время local polling/catalog attempt; отсутствие подтверждения не изображается
успехом. Narrow переносит приложения в строки, controls остаются14px по tokens.
Фоновое чтение, registry, SDK/API и lifecycle запуска этим UI-срезом не меняются.

42unit и actual private host/plugin/Git/SQLite/Windows native/visible Chrome suites
PASS: readonly summary, combined5source/legacy, Actions lost-ACK/shared intent/inline
решения. Wide1920/narrow544; no overflow/pageerrors. Это fixture, не installed и не
реальные приложения SM. Исторический кандидат: `artifacts/worktree-launch-status/compact-strip-candidate-2/`.
Evidence и команды — ITR-011 задачи worktree-launch-status и README набора тестов.

### Фоновые наблюдения рядом с прежним учётом (UI установлен в1.2.12)

Потребитель обнаруживает совместимые `application-launch-observation-v1` операции
версии1.0 в публичном каталоге. Читает только объявленные read-only GET с контекстом
проекта/worktree; ID и маршрут проектного адаптера не зашиты. Каталог не даёт прав
управления. Новых SDK/dependencies, агентских команд или host endpoints нет.

Наблюдения загружаются отдельно от прежнего management GET: первый готовый источник
виден сразу в списке, toolbar и вкладке; другие источники/управление его не задерживают.
Локальный loader — только до первых данных. Опрос источников3с, discovery TTL15с;
последние данные и server `observedAt` сохраняются при ошибке с адресным повтором.
Epoch/scope/unmount отсекают поздние ответы. Нет native/shell/file fallback.

Снимки не заменяют managed services, историю, Unknown или AInbox решения. Пустой
отдельный реестр не доказывает отсутствие прежних запусков. Имя компонента связывает
только представление: наблюдаемый UUID не даёт Stop. Inline Start/Stop идут прежним
host путём с fresh preflight и исходной квитанцией/instanceId. Известный active либо
неподтверждённый внешний запуск дополнительно блокирует новый Start этого компонента.
Общий host worktree gate сохраняется: параллельный callback того же worktree может
получить адресный отказ. Тяжёлый legacy GET не перенесён в backend cache этим срезом.

Первоначальный ITR-008 остановился на intermittent Chrome; его full combined и Actions
сценарии позднее полностью прошли на компактном1.2.11 (ITR-011), включая native exact
Start/Stop/Unknown, source error/disable/recovery и narrow. UI опубликован в1.2.12
по отдельному выбору пользователя; installed visual проверка заблокирована Chrome.
Исторический1.2.10 отдельно не переобъявляется проверенным/установленным.

### Компактный статус у worktree (source1.2.9)

Тот же пакет объявляет `repository.row-actions` и `worktree.toolbar`: отдельные
подписанные состояния каждого приложения (не общий счётчик)
показываются в списке и рядом с вкладками открытого worktree, не требуют открытия
«Запуска». Нажатие открывает прежнюю вкладку; на странице worktree используется
штатная host-навигация без перезагрузки и потери текущего документа.

Каждый видимый контекст читает прежний read-only `/worktree/application` независимо
от Git, с опросом раз в10секунд, без параллельных чтений одного элемента. На mount
нет Start/Stop, вопросов AInbox или автоматического восстановления команд. Первый
loader локальный; повторное чтение сохраняет данные. Время — server `observedAt`
последнего успешного GET, ошибка сохраняет его и предлагает адресный повтор.
Смена scope/epoch и unmount отменяют запрос; запоздалый ответ не переносится.

Основная копия не поддержана прежним API и явно предлагает открыть копию ветки,
не изображается остановленным приложением. Источник идентичен вкладке «Запуск»:
это не обнаружение самостоятельных запусков или посторонних процессов. Число
процессов не означает HTTP/E2E-готовность. Отключение пакета контролирует host.
Новые UI contributions/alias требуют штатной полной update-ветви с отдельным
согласием на обновление executable-пакета, не compatible scoped update/замены JS.

Проверка: `summary-state.test.mjs`, `summary-browser.mjs`, `run-summary.ps1` в
`tests/LaunchProviderRuntimeSmoke`. Actual host/native Git/API/оба slots и видимый
Chrome; инструкция повтора в README набора. Это fixture, не installed проверка.

### Время в карточке (source1.2.8)

Общее время считается от server `startedAt` исходной попытки, текущий этап — от
валидного progress timestamp. После результата показывается длительность и доступная
разбивка. Reload не начинает отсчёт заново. Полная история stdout не гарантируется;
нет данных — нет выдуманных измерений. Unknown/ошибка чтения не изображают продолжение
работы. У actions конец берётся только из подтверждённого `completedAt` результата.
Секундный UI tick не делает дополнительных сетевых запросов.

### Объявленные адреса запуска

Начиная с UI1.2.5 карточка работающего компонента показывает ссылки из явного
информационного stdout-сообщения, а не из имени сервиса, случайного лога или
сохранённого порта другого экземпляра:

```text
TG_APPLICATION_LINKS={"version":1,"at":"2026-11-26T14:00:00Z","links":[{"label":"Открыть","url":"http://localhost:45678/"}]}
```

Это package-local protocol рядом с progress, не новый host API/SDK capability.
Producer владеет фактическим адресом/path и публикует его после своих проверок.
Limits:4links,4096chars/record, label1..80, URL<=1024. Поддержаны http(s), loopback
и одночастные local aliases; без credentials/query/hash/control chars. Отсутствует
автоматический DNS trust/HTTP probe/переход: полный URL виден, открытие — явным
действием человека, новая вкладка с noopener/noreferrer. Никакие session permissions
или готовность приложения из строки не следуют. Empty links отзывает декларацию;
latest timestamp побеждает запоздавший старый вывод. Non-Running/error/no-live-PID
не показывает сохранённую ссылку. Не печатать credentials/config в metadata.

### Остальной сценарий

- Worktree → «Запуск»: явный состав с зависимостями, состояние/время последнего
  успешного GET, Start/точный Stop, сервисы/порты и полный доступный runtime-буфер.
- Нет default/all или автоматического выбора зависимостей. Mount/GET/опрос не запускают
  приложение, не создают задачи, процесс разработки или сессию.
- Профиль/binding берутся из свежего host GET. Lost acknowledgement сохраняется в
  browser scoped intent и сверяется GET без автоматического POST replay. Если попытка
  не обнаружена, отсутствие записи не доказывает исход потерянной команды: нужен
  отдельный поддерживаемый разбор, не слепой Start/сброс admission.
- Обращений/решений по запуску нет. Настройка выполняется напрямую в выборе
  провайдера; технический результат показан статусом и ошибкой, не вопросом человеку.
- Refresh не стирает содержимое/выбор/черновик и не
  изменяет время последнего успеха при ошибке. PID/Owned не доказывают HTTP/E2E.
- Нужен host с `/worktree/application`; прежние decision/recovery routes удалены.
  При несовместимости восстановите/обновите host штатно, без shell/native/DB fallback.

Проверки и точные limits: `tests/LaunchProviderRuntimeSmoke/README.md`. UI проверяется
на собственном fixture с настоящим plugin slot/HTTP/SQLite/Git/Windows Job и видимым
Google Chrome. Это не установка в рабочий TodoGraph и не реальный ServiceManagement.
