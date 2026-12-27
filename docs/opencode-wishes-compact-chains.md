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
Результат не объявляется принятым человеком или визуально готовым; следующий
предметный выбор — адресная доработка helper для доказуемой привязки окна либо
явная отсрочка визуального этапа. Git push отдельно не согласован.
