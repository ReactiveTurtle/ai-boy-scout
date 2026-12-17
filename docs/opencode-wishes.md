# Очередь задач в OpenCode — незавершённый этап №11

## Состояние

Исходники `opencode/plugins/wishes`, ID `boy-scout-wishes`, версия **0.1.3**.
Локально подключены server/RPC и подготовленный GUI bundle. **Пользовательская
панель пока недоступна в проверенном OpenCode Web 2.2.7. Это не готовая UI-фича.**

Видимый maximized Google Chrome (`viewport:null`) подтвердил: серверный плагин
присутствует в «Настройки → Расширения → Плагины», но браузер не запрашивает
`/api/plugin/gui`, а пункт очереди в меню проекта отсутствует. Ошибок JS нет.
V2 документация `build/plugins/gui` описывает GUI SDK для OpenCode Desktop;
Desktop и TUI этим этапом не проверены. Выбор поддержанного интерфейса остаётся
за пользователем: TUI contribution либо Desktop, без DOM-инъекций в Web.

Пользователь согласовал сначала OpenCode-плагин, временно оставив TodoGraph
`wishes`1.0.2 неизменным. Отдельный штатный uninstall не найден: existing retirement
требует TodoGraph replacement. В этой задаче он не расширяется; disable не uninstall.

## Владельцы и доступ

- Файловой очередью/историей/UUID владеет прежний `scripts/wishes.ps1`.
  Только `status -Json -Limit 20 -Offset N`, не чтение registry files.
- Планировщик и `wish-pool.ps1` остаются независимыми; ни одного второго dispatcher.
- Глобальное подключение нужно GUI SDK; UI contributions ограничены local-server
  сессиями проекта `repositoryRoot`. RPC сверяет свой location с входным directory
  и проверяет общий реальный Git common directory: чужой проект получает отказ.
- Native preview получает сохранённый session ID из очереди, проверяет его location
  и читает только публичные OpenCode API через `opencode api get`.
  В actual server-plugin context2.2.7 отсутствовали нужные методы, несмотря на более
  широкий generated client. CLI сохраняет discovery/auth локального shared service;
  credentials, provider files и БД плагин не читает. Это **OpenCode**, не TodoGraph
  интеграция; правило SessionManagement внутри TodoGraph не меняется.
- Нет prompt, reply, resume, create, interrupt и решений за человека. UI-кнопка
  только открывает существующую сессию штатным host tabs API (ещё не UI-проверено).
  `review`1–4 не исполняются и автоматически не previewed.

## Нагрузка и lifecycle

На canonical root общие process-wide lanes: Git access1active/8waiting,
queue CLI1active/8waiting/cache5s, native preview2active/8waiting/cache10s.
Каждый кеш до32ключей, single-flight; переполнение — явный отказ с повтором.
Глобально разделены только lanes, не implementation objects старого поколения.
После последнего lease owner отменяет активные чтения и отвергает ожидающие.
Subprocess deadline20s, native preview общий deadline20s, stdout до2MiB.

GUI задуман с polling15s только видимой панели/вкладки, двумя preview workers,
локальным retry, независимой загрузкой очереди/сессий и last-good/time.
Изменение directory/page отменяет клиентские запросы и ограждает поздние ответы.
Эти frontend свойства **не считаются проверенными** до actual Desktop/TUI проверки.

## Подключение и воспроизводимость

Build toolchain: first-party MIT `@opencode/plugin`2.2.7, host Solid/UI и официальный
Vite preset. Vite исправлен до7.3.8. Runtime package не содержит npm dependencies:
SDK предоставляет OpenCode. `npm audit --omit=dev` —0; в dev-дереве SDK2.2.7 остаются
advisories transitive package tooling. Не запускать dev server и не обновлять OpenCode
или транзитивные major версии автоматически ради зелёного audit.

Все build/test команды — через `scripts/invoke-verify.ps1` со своим SessionId:

```powershell
npm.cmd --prefix opencode/plugins/wishes test
npm.cmd --prefix opencode/plugins/wishes run build
node tests/OpenCodeWishes/owner-live.mjs
node tests/OpenCodeWishes/installed-rpc.mjs artifacts/opencode-wishes-my-proof
node tests/OpenCodeWishes/inspect.mjs artifacts/opencode-wishes-my-ui http://127.0.0.1:28894/ --queue
```

Последние два runner пока адресуют существующую сессию/worktree №11, не создавая
новую. `inspect.mjs` использует только local one-time pairing; без remote exposure,
не сохраняет pairing link/credentials в evidence. `--extensions` показывает реальную
строку серверного плагина; `--queue` сейчас ожидаемо заканчивается UI blocker.

После отдельно разрешённого подключения `node scripts/install-opencode-wishes.mjs
D:/Projects/boy-scout [<точный-прежний-packagePath>]` создаёт собственный новый
immutable package в `%LOCALAPPDATA%/boy-scout-opencode/wishes/<version-hash>`, сохраняет
release fingerprint и атомарно добавляет/меняет только свою запись глобального
`opencode.jsonc`. При несовпадении предыдущего адреса/конкурентном изменении config
отказывает; не переписывает неизвестный JSONC. Это не npm publish и не TodoGraph updater.
Установленный путь не зависит от удаления task worktree. Старые own snapshots
сохранены для диагностики, не являются разрешением на rollback TodoGraph.

## Проверки и остаток

- 7 targeted tests: single-flight, общий budget/очередь, early independent result,
  ошибка/retry, cancellation/cleanup, bounded cache, reload leases, foreign Git отказ.
- Actual owner CLI: очередь Running/PID31836, сохранённая №9 Idle и последнее сообщение
  читаются без session mutation; после внешнего restart OpenCode dispatcher сохранил PID.
- Actual installed RPC, binding/foreign refusal и неизменность projection проверяются
  `installed-rpc.mjs`; результаты в `artifacts/opencode-wishes-rpc-0.1.3-r2/result.json`.
- Real Chrome screenshots: `artifacts/opencode-wishes-inspect-r6/failure.png`
  (меню без очереди), `artifacts/opencode-wishes-inspect-r11/opencode.png`
  (серверный плагин в Extensions). Они просмотрены, но **не доказывают работу панели**.

Остаток: согласовать реальный UI-host, проверить установленный интерфейс/навигацию/
ошибки/hidden polling и открыть сессию без отправки prompt. Затем локальный commit/
finish в границах выбранного этапа. Настоящее удаление TodoGraph wishes остаётся
отдельным согласованием lifecycle. Push не разрешён.
