# Компактный список wishes — 0.3.12

По просьбе пользователя: цепочки прямо в списке, не более 40 символов текста,
затем `…`; полный текст — через существующее «Enter Подробности» или клик.

Владелец — OpenCode `boy-scout-wishes`, не host TodoGraph. Меняются только TUI и
его view-model. Новых библиотек нет: Unicode-графемы считает стандартный
`Intl.Segmenter`; переносы/пробелы сводятся к одному пробелу только при отображении.
Заголовок и причина в списке ограничены 40 графемами плюс `…`. Полный заголовок
и неизменная полная причина остаются в панели подробностей.

Цепочка строится по typed `block.observation.pendingIds` с прежней проверкой
`wish-dependencies-v1`; integrated и исторический текст не становятся рёбрами.
Используются все прочитанные страницы, независимо от фильтра списка.
Например: `№39 → №38 → №27 → №22`, ветвление — `№32 → [№30 → …; №31 → №16]`.
В списке цепочка тоже ограничена 40 графемами. В подробностях — расширенная
цепочка с общим бюджетом 64 узла / глубиной 16, затем `…`; это защита от
экспоненциального разворачивания ветвлений. `?` обозначает недоступное продолжение,
`↻` — цикл. Отсутствие строки/Unknown не означает готовность. При ошибке/устаревании
очереди показаны последние данные и действие повторного чтения; время не обновляется.
Для ресурсных блокировок остаётся прежняя typed FIFO-сводка.

База — main `deca85b`, без незавершённого consumer 0.4.0 из `773a607`.
Сохранён установленный порядок 0.3.11: Назначено → Выполняются → Ожидают ответа →
Заблокированы → Другие → Завершены. Соответствующая маленькая view-model правка
сверена с установленным immutable пакетом; dirty worktree №44 не редактируется,
не коммитится, её статус и незавершённые проверки не закрываются этим изменением.
№28 остаётся у исходного владельца: эта адресная просьба выполняется в текущем чате,
не создаёт новую задачу и не объявляет №28 завершённой.

Прокрутка/выбор по ID, чтение времени ответа, owner API/guards, статусы/история,
dispatcher, доставка сообщений, permissions и SessionManagement не меняются.
Чистый original package для сравнения с установленной 0.3.11:
`D:/Projects/boy-scout-wish-000044/artifacts/wish44-package-0311-r1`.
Проверки и фактическая поставка фиксируются ниже после выполнения; source не
означает установленную готовность.

## Проверки и поставка 27 декабря 2026

- **75 Node tests, TSX parse и build PASS**, original verify
  `242d283ef19443d78deeda2118903a4a`. Первые адресные tests выявили только старые
  ожидания пяти групп вместо уже установленного порядка 0.3.11; они обновлены.
- Clean output 0.3.11 и installed сверены побайтово; candidate совпадает с source,
  owner/RPC/index/read lanes/GUI не меняются даже после нормализации CRLF.
  Preflight — `dd0c604596174a15ad2bfcfb0966297f`.
- Controlled **настоящий TUI renderer PASS**, без PNG/визуального PASS:
  `artifacts/compact-chains-renderer-r3`, verify `cfe240488abd405f9873d6166a9c7ef0`.
  Проверены 40 графем, полный текст в подробностях, цепочка/ветвление, Unknown,
  ошибка/recovery, FIFO, выбор после refresh и close/open; promptsSent=0.
  R1 не PASS: assertion не учитывал обычный перенос строки. R2 отказал
  до запуска: reuse адресовал не корневую fixture. R3 использует original fixture
  и последний настоящий client receipt, без переписывания прежних evidence.
- **Штатно установлена 0.3.12** в
  `%LOCALAPPDATA%/boy-scout-opencode/wishes/0.3.12-4a3b767cfa93dd43`,
  fingerprint `4a3b767cfa93dd43357610359710162d69feac5cec175e19415a18f532d732bf`.
  Original update `e09a2fead642432aba14bf02afa75eb3`, child
  `37df8672674a4a8e8840bb0a8fbf96a5`, оба завершились с кодом 0.
  Receipt — `artifacts/compact-chains-install-receipt.json`; **не переустанавливать**.
  Никакого вызова restart/reload/Recover от этого исполнителя не было.
  После внешнего рестарта сервера установка не повторялась.
- **Actual installed renderer PASS**, без injection, на собственной существующей
  сессии: `artifacts/compact-chains-installed-r1`, verify
  `be7a046747674f2a9a2f93e827911683`. Runtime catalog подтвердил active/точную
  version/fingerprint; настоящие №22/39/32, цепочки, полная причина, выбор после
  refresh/close-open. PromptsSent=0, новая сессия для этого прогона не создавалась.
- **Видимая проверка не завершена.** Native R1
  (`02cdb13f82dc452a9d5d77891b346bf6`) остановлен до активации:
  `FocusOwned: exact owned HWND/root/rootowner not confirmed`.
  `cleanup.json` подтверждает ClosedExactClient. PNG нет; защитные проверки не
  ослаблялись и тот же отказ вслепую не повторялся. Renderer-only не заменяет
  визуальный просмотр; Chrome не является renderer этого terminal UI.
  Снимок для завершающего сравнения с генератором поэтому также недоступен.
- Применение UI в прежних клиентах не подтверждено: инвентаризация обнаружила
  прежние процессы OpenCode без MainWindowHandle; она не определяет их проект
  и не доказывает обновление. Единственный WindowsTerminal `360708` имеет заголовок
  Windows PowerShell, не подтверждён как клиент очереди. Никаких принудительных
  перезагрузок или закрытия этих процессов не было.
- npm ci показал 23 advisory в прежнем dev-toolchain (16 moderate/4 high/3 critical);
  это прежний предмет `BSR-949970fbea7fc16115f53f4e3b2e062d`, не разрешение audit fix.
  Отдельный отказ AInbox configuration:unavailable в новом worktree зарегистрирован
  как `BSR-bd027a19e2e3ac4200f1969dc07012b2`; он не исправлялся этим UI-пакетом.

Сохраняемый повторный сценарий — из этого worktree, через invoke-verify со своим
SessionId, обязательно новый output:

```powershell
node tests/OpenCodeWishes/compact-chains-tui.mjs artifacts/my-installed-ui artifacts/compact-chains-package-r1 --installed
# Без OS input/capture; не визуальный PASS:
node tests/OpenCodeWishes/compact-chains-tui.mjs artifacts/my-installed-renderer artifacts/compact-chains-package-r1 --installed --renderer-only
# Controlled reuse: original fixture + последний реальный receipt, не новый чат:
node tests/OpenCodeWishes/compact-chains-tui.mjs artifacts/my-controlled artifacts/compact-chains-package-r1 --renderer-only --reuse=artifacts/compact-chains-native-r1 --client-proof=artifacts/compact-chains-renderer-r3
```

Для installed runner `OPENCODE_SESSION_ID` должен принадлежать текущему worktree;
перед живой проверкой нужны свежие desktop/identity guards. Слепой повтор отказавшего
FocusOwned не разрешён: сначала нужен поддержанный путь подтверждения окна.
Это историческое состояние до следующего адресного решения человека; итоговый
визуальный результат и исправление helper описаны далее. Git push не согласован.

## Завершение визуальной проверки после согласия «Доработать helper»

В разрешённой области изменены только `tests/OpenCodeWishes/terminal.ps1`,
`focus-owned.ps1`, связанные tests и новый одноразовый `terminal-child.ps1`.
Диагностика без активации подтвердила Win32-связь:
`PseudoConsoleWindow → GA_ROOTOWNER → Windows Terminal`. При обычном запуске
default terminal мог маршрутизировать тест в уже существующее общее окно.
Оригинальный отказ защиты был правильным; он не стал PASS задним числом.

Новый opt-in `-DedicatedTerminal` использует документированный
`wt.exe -w new --maximized`, одну вкладку с nonce исходного LaunchId и bootstrap,
который сохраняет original intent до единственного запуска OpenCode. Учитываются
точные PID/время/exe клиента и supervisor, нативный `GetConsoleProcessList` (ровно
эти два процесса и текущий helper), PID создателя pseudoconsole, Win32 root-owner,
точная identity процесса Terminal и UIAutomation: ровно одна выбранная тестовая
вкладка. HWND/host/supervisor pin сохраняются до возможного focus API и повторно
проверяются. Неизвестный scope/чужая вкладка/смена identity/desktop lock дают отказ,
не fallback. Legacy direct-window path не принимает dedicated evidence.
Последующие capture/input не восстанавливают потерянный foreground.

Новые отрицательные adapter tests проверяют неполные/чужие/изменившиеся bindings,
лишние процессы и replay. Полный снимок экрана не требует console-font API,
который недоступен ConPTY; pointer/hover/Inspect по-прежнему требуют прежнюю геометрию.
Ни размер окна, ни viewport, ни настройки чужих Terminal не менялись.

Read-only diagnostic evidence — `artifacts/compact-chains-window-read-r{1,2,3}`.
Native R2 отказал до активации: binding ещё ожидал PID клиента вместо фактического
bootstrap-создателя console. R3 подтвердил focus binding, но полный capture
остановился на ненужном для него CellSize; оба не считаются PASS и не перезаписывались.

**Controlled native R4 PASS**, verify `dc7e827b22504530b5ca8f2528d7650d`:
`artifacts/compact-chains-native-r4/`. Все пять PNG фактически просмотрены:
compact-chain, full-details, branching, unknown-chain, resource-queue.
В списке видны компактные строки и цепочки, полная причина доступна отдельно;
ветвления/Unknown/FIFO не скрыты длинным handoff, текст не перекрывает действия.
Выбор после refresh/reopen сохранён. Это реальное maximized окно, не искусственный
viewport и не растеризация текстового буфера в картинку.

**Actual installed visible UI PASS**, verify `c1161335fc134fda928b4ab50647916c`:
`artifacts/compact-chains-installed-visible-r1/`. Три настоящих PNG просмотрены:
compact-chain, full-details, branching. Production queue без injection показывает
`№39 → №38 → №27 → №22`, №32 с ветвлением и `…`, сокращённые заголовки/причины
и неизменную полную причину в подробностях. Явных обрезаний управляющих элементов,
наложений или изменений шрифта нет; 40 символов могут занимать две обычные строки.
Cleanup закрыл только свой клиент; `AlreadyForeground/activationCalled=false`.
Чужие окна, pending decisions, session messages и очередь не менялись.
Установленный payload 0.3.12 не менялся, повторной установки не было.

Это подтверждает изменённый сценарий в установленном клиенте, не применение во всех
старых скрытых клиентах: их список выше остаётся непроверенным. Остальные проекты
не активировались. Человеческое принятие и push не выводятся из UI PASS.

Финальный прогон **80 tests + installed visible UI PASS**:
`2acadafd7f164e1bb8eed1adb8c3e0bd`,
`artifacts/compact-chains-installed-visible-r3/`. Все три финальных PNG просмотрены.
R2 не PASS: script-scope `$key` конфликтовал с ValidateSet параметра `Key`;
переменная переименована, добавлена AST-регрессия против такого затенения.
Финальная проверка immutable bytes также подтверждает тот же установленный
fingerprint и неизменность non-UI payload (`2512bd55e11d4f1db3306520707b9df2`:
byte proof/79 tests PASS, последовавший R2 UI в этой операции не PASS).

Генератор: каталог видит `openai/gpt-image-2` / GPT Image 2 (ChatGPT), но
штатный **config preflight отказал** на проверке ChatGPT/Codex endpoint
(`1ac68eaeb8ac438ebc15e56c9afd276d`). Это не доказательство другого провайдера:
подходящий маршрут не подтверждён текущим ответом API. Генерация/концепт не
выполнялись, настройки/провайдер не подменялись. Снимки настоящего UI выше доступны.
