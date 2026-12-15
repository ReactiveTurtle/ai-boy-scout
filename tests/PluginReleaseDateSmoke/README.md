# Дата выпуска конкретной версии плагина

Optional `releasedAt` — author-owned ISO8601 UTC timestamp в manifest точной
версии. Не дата установки/запуска/mtime. Legacy без metadata остаётся неизвестным;
нельзя записывать прошлым версиям сегодняшнюю дату ради заполнения UI.

## Runtime/UI

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/PluginReleaseDateSmoke/installed.mjs artifacts/plugin-release-date/repeat-<unique>'
```

Visible Google Chrome/maximized/viewport:null с ранее разрешённым --disable-gpu,
без resize/viewport emulation. Только GET; любые writes блокируются до сети.
Нужен новый output и настоящий git-worktrees с собственной release metadata.
Проверяются API→общая карточка→детали→project settings, точная ISO date в time,
реальный legacy без даты и финальный возврат к настоящему каталогу.
`--before` снимает прежний экран без предположения о поддержке releasedAt.

## Контракт и агентские инструкции

Через invoke-verify:

```powershell
dotnet run --project tests/PluginCommandsSmoke -- --release-date-only
powershell.exe -NoProfile -File tests/PluginReleaseDateSmoke/installer-metadata.ps1
node --test tests/PluginReleaseDateSmoke/release-date.test.mjs
dotnet run --project tests/PluginWorkshopSmoke -- --autonomy-only
```

C# проверяет raw bounded syntax/UTC/calendar/types/casing/duplicates и typed
round-trip; PS — совпадающую timestamp/legacy границу. Frontend использует один
UTC calendar formatter в двух реальных VM, не локальную дату/новый current time.
Workshop smoke проверяет реально переданный ДО правок guide initial/continuation/
recovery; старые pinned intents не переписываются и не получают новые permissions.

`prepare-release-metadata.ps1` готовит новую2.3.8 из immutable2.3.7: меняется
только plugin.json/version/releasedAt, UI/backend byte-identical. Это настоящий
НОВЫЙ выпуск для демонстрации metadata, не backfill2.3.7. Подготовка не устанавливает
код; новый host/schema validation должен быть опубликован до scoped package update.
