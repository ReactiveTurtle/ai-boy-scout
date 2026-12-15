# Координация выкладки одного плагина

## Статус и границы

Первый production-срез предоставляет **инфраструктуру блокировок maintenance-команд**.
Он не является установщиком, API/UI установки или hot reload работающего backend.
Поверх него ITR-012 добавляет отдельный [локальный scoped updater](plugin-local-maintenance.md)
с host-owned C#/PowerShell-совместимым admission и named pipe. Его publication/status
проверяются отдельно: сам wrapper по-прежнему не является разрешением или installer.
`PluginCatalog` использует [isolated-v1 backend lifecycle](isolated-plugin-runtime.md);
backend startup/root-DI loader удалён в ITR-031, UI-only default сохраняется.
Подготовленный явно установленный backend обновляется через локальный scoped updater,
не через произвольный `Command`. Полное обновление host сохраняется для самого host,
явной initial installation/контрактных изменений и ещё неподдержанных случаев.
Не выдавать успешный wrapper за подтверждение reload.

Прототип: `tests/PluginReloadSpike/README.md`; actual host/DLL/HTTP/worker/leases/
collection/maintenance fault tests: `tests/IsolatedPluginRuntimeSmoke/README.md`.
ITR-026/027 отделяют host publish/static deploy от package files и переводят
существующие bundled IDs на тот же scoped publisher с exact original baselines.
Статус проверки/публикации startup/verifier cutover — ITR-030/031. Создание и
проверка пакета по-прежнему не разрешают его устанавливать/активировать.

## Блокировки

| Операция | Порядок |
| --- | --- |
| Полная выкладка | Exclusive `todograph-update.lock` → build/test |
| Активное поручение мастерской | Shared `todograph-update.lock` → native create/authoring/проверки → terminal fence и drain → release |
| Статика host UI без остановки API | Shared `todograph-update.lock` → build/test → static publication |
| Maintenance одного plugin ID | Exclusive `plugin-update-locks/<id>.lock` → Shared `todograph-update.lock` → optional build/test |

Все участники используют прежний FIFO-протокол с живыми файловыми дескрипторами.
Соседние Shared допускаются одновременно; один ожидающий Exclusive не обходится
более поздними Shared. Поэтому разные ID могут работать параллельно, одинаковый ID
сериализован, а полная выкладка не пересекается ни с одним активным плагином и не
голодает из-за нового потока читателей. Локально ожидающий второй update того же ID
не занимает shared-допуск, пока не закончится первый.

Файл полной выкладки **тот же**, не новый параллельный lock: уже работающий прежний
updater с Exclusive-дескриптором также исключает Shared. Метаданные Shared относятся
к последнему допущенному участнику, не обещают перечислить все активные сессии.
Файлы после завершения сами по себе не означают занятость. Не удалять locks/tickets
и не останавливать чужие процессы ради продвижения очереди.

## Защита мастерской при полной выкладке (ITR-041)

На подготовленном AppHost мастерская получает Shared-допуск **до** создания или
продолжения native-сессии и удерживает его до завершения authoring/MCP/проверок,
cleanup и сохранения terminal/unknown состояния. Ожидающая полная выкладка ещё
не удерживает build/test: активный `plugin_verify` может закончиться без deadlock.
Более поздние поручения сохраняются Queued, не создавая native-сессий/prompts до
допуска; UI показывает причину ожидания и прежний Stop, не ложный permission.
Если host останавливается до попытки native create/input, тот же dispatch остаётся
Queued и продолжается после запуска. Начатое или неизвестное создание/отправка
не сбрасываются и не повторяются этим механизмом; явный Stop не является resume.

Обновление ждёт и при настоящем запросе решения человеку. Оно не отвечает за него,
не отменяет поручение и не переотправляет неизвестное действие. Для более ранней
выкладки пользователь может явно остановить нужную работу в мастерской; Stop ждёт
drain. Отказ/Stop/unknown не превращаются в автоматический новый prompt.

AppHost связывает локальный admission seam driver с прежним host FIFO; нового
HTTP API, plugin capability или provider fallback нет. Отсутствующая composition
fail-closed оставляет поручение в понятном ожидании. Это защита выбранного lifecycle
мастерской, не утверждение, что все старые фоновые сценарии уже участвуют в admission.

`deploy:todo-graph-ui` использует Shared режим `invoke-update.ps1`, без остановки
API; полные install/remove под Shared отвергаются до elevation и побочных эффектов.
Ожидающий Exclusive сохраняет FIFO-приоритет и перед более поздним UI deployment.
Первое обновление старого host ещё не защищено новым кодом: отдельно подтвердите
неактивность мастерской перед bootstrap; не выдавайте source/build PASS за уже
установленную защиту. Фактические проверки/публикация — ITR-041.

## Wrapper

`scripts/invoke-plugin-update.ps1` принимает:

- `SessionId` — стабильный уникальный ID текущей агентской сессии;
- `PluginId` — канонический ID, `^[a-z][a-z0-9-]{1,63}$`, не путь;
- `BuildCommand` — необязательная сборка/проверка через общую `invoke-verify.ps1`;
- `Command` — последующий maintenance-шаг на собственном неизменяемом артефакте.

Wrapper не определяет владельца/версию/состав пакета, не делает validation/backup,
не меняет файлы и не вызывает reload самостоятельно. Эти проверки и durable
состояние принадлежат поддержанному publisher/host workflow, а не wrapper. Имя ID в
параметре не является правом установить новый код. Shell мастерской не выдаётся.

Оба scoped locks удерживаются от допуска до конца Command. Общий build lock
освобождается после успешного BuildCommand: публикация, ожидание запросов/workers и
готовности не должны мешать независимым сборкам. Поэтому Command **не должен**
заново собирать или читать изменяемые общие build outputs; BuildCommand должен
подготовить отдельный неизменяемый пакет, а реальный publisher — повторно проверить
его состав/хеши перед заменой. Build failure не запускает Command.

`BOY_SCOUT_PLUGIN_UPDATE_SESSION`/`BOY_SCOUT_PLUGIN_UPDATE_ID` отмечают текущую
maintenance-область и предотвращают вложенный обратный порядок. Это не аутентификация
и не право обходить host guards. Полный update запрещён из plugin wrapper;
wrapper запрещён внутри verify/update/другого scoped wrapper.

## Проверка

Из корня репозитория, одной защищённой цепочкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/workspace-lock-smoke.mjs; if ($LASTEXITCODE -eq 0) { node tests/plugin-update-lock-smoke.mjs }'
```

Первый тест сохраняет прежние Exclusive/FIFO/recovery/build-publication гарантии.
Второй запускает **копии wrappers в собственных fixture-каталогах** и независимые
file latches: разные ID одновременно, одинаковый ID по очереди, полная выкладка и
writer fairness, cohort после full update, аварийное завершение waiter/holder,
разделение build/publication, failure до публикации, ошибки/exit code/lock-order и
невалидный ID. Дочерние команды — только fixture file actions, не настоящие сборки
или обновления; production queues и установленные пакеты не затрагиваются.

Сохраняемый результат нового теста: `artifacts/plugin-update-lock-smoke-*/result.json`.
Этот smoke доказывает межпроцессную координацию, **не runtime-перезагрузку DLL**.
