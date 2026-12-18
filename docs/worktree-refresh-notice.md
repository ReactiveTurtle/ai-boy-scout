# Обновление worktree без лишнего подтверждения — wish18

## Изменение

Владелец — существующий `git-worktrees`, `Web/catalog.mjs`, не общий SDK.
Удалено только присваивание `notice` со строкой «Принудительное обновление запрошено.»
после ответа `catalog/refresh`. Другие уведомления (копирование, открытие папки),
ошибки, команды, inline UI-003 loader, доступное состояние и duplicate guard сохранены.
Backend/API/SDK/расположение элементов не менялись; новых библиотек нет.
Похожая строка в `git-changes` относится к другому сценарию и не затронута.

Перед правкой и выкладкой проверены очередь, ветки и незакоммиченные файлы:
№15 исследует contribution latency в отдельном новом runner; №16/17 ожидали ответа,
изменений файлов не имели. Пересечений source/version на момент выкладки не было.
Их workflow, SDK, удаления/AInbox и worktree не изменялись. Новая версия и original
ниже должны учитываться следующими обновлениями этого же пакета.

## Установлено и проверено

`git-worktrees 2.3.21`, scoped operation
`4c75fab4-958c-4cd0-b8e0-b0b817bb49e4`: Succeeded / Completed / Running.
Host и другие пакеты не перезапускались. Maintenance client запускался из канонической
основной установки; в task worktree опубликованного AppHost нет. Полный host update
не выполнялся. Exact original — проверенный пакет2.3.20 из wish9; helper сверил
полный manifest кроме версии/даты и сохранил все файлы backend побайтно.
SHA256 нового пакета: `79cd20f89de37a25364257c88f6ec5219cf7fead5694651197c0e020328de240`.

- 4 проверки actual owner `load` — PASS: задержанные manual/background success/failure,
  отсутствие уведомления, сохранность last-good при ошибке, время только из успешного
  ответа, освобождение busy и защита от дубля.
- Installed Chrome runner r2 — 13 проверок PASS, `errors=[]`, `blockedWrites=[]`.
  Видимый Google Chrome, `--start-maximized`, `viewport:null`; WTS подтвердил Unlocked.
  SHA256 реально отдаваемого bundle совпал с подготовленным пакетом.
- Задержанный успех и задержанная ошибка ручного refresh через Enter/Space: inline
  spinner/aria-busy/disabled, неизменное время до ответа, отсутствие notice после
  успеха и ошибки, сохранённая полезная ошибка с retry, восстановление после ошибки.
- Реальный фоновый poll с контролируемой задержкой/ошибкой сохраняет строки, ввод,
  прокрутку и последнее успешное время; loader кнопки не мигает. Успешный ответ
  обновляет время; проверены units интервала, reduced-motion и видимый focus.
- Финальный отдельный live-only проход — PASS. PNG просмотрены: действие и время
  читаются, лишней строки нет, inline loader и ошибка видны в controlled состояниях.

Контролируемые ответы перехватывались только в браузере, production POST не отправлялись.
Не выполнялись реальные удаления, SM Start/Stop/build и AInbox decisions. Полная
регрессия других плагинов и screen reader не проверялись. Концепт/редизайн не создавался.

## Артефакты и повторение

Независимо от cleanup worktree сохранены в
`%LOCALAPPDATA%/Temp/opencode/wish18-verified-ses_d77cd5f99ffec8yWU6YujIkZ69`:

- `git-worktrees/` — exact original2.3.21 для следующего update;
- `preparation.json` — hashes/сохранённые backend files; `installed=false` описывает
  только этап подготовки, результат установки — отдельная операция выше;
- `controlled/` — PNG и result.json браузерных controlled сценариев;
- `live/installed-live.png`, `live/result.json` — финальный реальный экран;
- `wish18-session-lock-final.json` — WTS evidence. Browser profiles не копировались.

Сохраняемый runner: `tests/WorktreeCatalogSmoke/refresh-labels-installed.mjs`.
Из корня сохранённого репозитория, свой SessionId и новый отсутствующий output:

```powershell
& scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node --test tests/WorktreeCatalogSmoke/refresh-notice.test.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node tests/WorktreeCatalogSmoke/refresh-labels-installed.mjs artifacts/wish18-repeat-new "$env:LOCALAPPDATA/Temp/opencode/wish18-verified-ses_d77cd5f99ffec8yWU6YujIkZ69/git-worktrees"'
```

Перед повтором подтвердить разблокированную сессию штатным
`tests/WorktreeCatalogSmoke/read-session-lock-state.ps1` под verify; при Locked/Unknown
отложить только Chrome. Runner требует реально установленный совпадающий bundle;
после следующей версии нужен её точный пакет, не подмена SHA assertion.
