# №22: актуальные ожидаемые зависимости — предложение

Статус: пользователь адресно согласовал только read-only поля `pendingIds` /
`integratedIds`, capability `dependencyObservation=wish-dependencies-v1` и свежую
проверку canonical owner. Реализация и проверки выполняются; готовность не заявлена.

## Проверено

- №21 done, commit `d8c576b5cd6a7bd693615bd79fd6cec2ed8d00a6` включён
  fast-forward в `wishes/wish-000022`; рабочая копия перед исследованием чистая.
- Владелец данных/проверки — `scripts/wishes.ps1`, отображения — существующий
  OpenCode-плагин `boy-scout-wishes` (`opencode/plugins/wishes`), не TodoGraph.
- `TestWishDependencies` проверяет reachable graph и точный done commit в main,
  но возвращает pending IDs только внутри локализованного `message`.
- `Get-WishPoolStatus` передаёт сохранённое dependency observation без свежей
  проверки. Плагин получает страницы по20, поэтому локальная фильтрация done
  не может достоверно определить интеграцию.
- `blockSummary` выводит весь исторический `block.dependsOn`.
- №24/26/27/28 и последующие UI-задачи blocked; №16 waiting, владеет updater.

## Предлагаемая минимальная граница

1. Аддитивная capability `dependencyObservation=wish-dependencies-v1` в прежнем
   `wish-queue-status-v1`. Для dependency observation: прежние `state`,
   `checkedAt`, `pendingIds`, `integratedIds`, `message`, `nextAction`.
2. `pendingIds`/`integratedIds` достоверны только при успешной проверке
   Pending/Ready. Unknown не имеет подтверждённого разделения (null, не пустой
   успешный результат). Missing/cancelled/cycle/Git failure остаются Unknown.
3. Единственный owner checker используется и прежним admission, и свежей
   read-only проекцией status. Никакого второго dependency engine в плагине.
   Проверять зависимости только задач возвращаемой страницы, но по полному
   owner snapshot, последовательно, без параллельных Git-процессов.
4. `dependsOn`, block UUID/reason/createdAt, History и сохранённые observations
   не переписываются чтением. Typed результат не меняет task status, slot,
   delivery и native/question/permission admission.
5. Sidebar: только подтверждённые pending IDs. Ready — «Зависимости готовы;
   проверяется допуск», не «выполняется». Unknown/старый контракт — явная
   неподтверждённость и действие проверки, без исторического списка как актуального.
   Подробности отдельно показывают исходные зависимости и подтверждённые integrated.
6. Ошибка чтения сохраняет last-good данные и прежнее время успеха; при Unknown
   время попытки не выдаётся за успешное подтверждение интеграции.

## Проверка после согласования

Owned fixtures: две зависимости/одна интегрирована/все интегрированы; зависимость
вне страницы; done с неподтверждённым commit; missing/cancelled/cycle/Git error;
Unknown recovery; старое наблюдение; отказ owner read и last-good; неизменность
исходной истории/UUID; новый процесс и повторное открытие UI. Затем актуальный
immutable package и установленный maximized native TUI sidebar/details с сохранённым
runner и реальными PNG. Реальные задачи/зависимости не меняются ради тестирования.

Установка/dispatcher handoff и актуальный порядок поставки сверяются отдельно с
владельцем №16; исследование не является разрешением на них. Push исключён.
