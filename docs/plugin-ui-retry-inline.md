# Повтор загрузки внутри алерта — 2.3.19

Отдельная согласованная доработка после завершённой wish10 (2.3.18).
Владелец представления — UI SDK, потребитель — git-worktrees.
Выбранная пользователем идея уже показанного концепта: UI-003 кнопка
«Повторить загрузку» справа внутри алерта; диагностика отдельно ниже.
Крестик закрытия, декор и независимый редизайн не перенесены.

Аддитивный `tg-alert-v2` позволяет сосуществовать со старой регистрацией v1.
Запросы, read-only retry, busy guard, ownership/disabled и backend не меняются.
Пакет готовится из сохранённого проверенного original 2.3.18; скрипт
`tests/PluginDiscoverySmoke/prepare-ui-release.ps1` сверяет контракт, inventory,
неизменность исходников во время сборки и побайтовое сохранение backend.

Сохраняемый Chrome-сценарий:
`tests/PluginDiscoverySmoke/contribution-errors-installed.mjs`.
Дополнительно к прежним проверкам он измеряет положение кнопки внутри и справа
от текста алерта. Только maximized Chrome, viewport:null, браузерные fixtures;
API mutations запрещены. Реальные удаления и SM-команды не выполняются.

Пакет: `%LOCALAPPDATA%/Temp/opencode/retry-inline-2319-release/git-worktrees`.
Штатный scoped Update `c8f6c1a0-823d-42b4-9ec8-367302f71485` завершился
`Succeeded / Completed / Running`, версия 2.3.19, без restart host/других пакетов.
Recover или offline repair не потребовались.

Установленный JS совпал по SHA256 с подготовленным пакетом. Chrome runner прошёл
9 групп проверок, включая геометрию retry, Enter/Space, busy duplicate guard,
диагностику, сохранность DOM/ввода/времени, disabled/foreign guards и delayed
navigation/disposal. `blockedWrites=[]`, `pageErrors=[]`. Contribution status/scope
regression runners также PASS (DOM double, не заменяет installed Chrome).

PNG и JSON: `%LOCALAPPDATA%/Temp/opencode/retry-inline-2319-checks`.
`fixture-plugin-final.png` — контролируемая ошибка с фокусом на retry;
`installed-final.png` — восстановленный рабочий экран. Скриншот ошибки просмотрен:
кнопка справа внутри рамки, текст читается без обрезания, диагностика отдельно,
остальной список и действия сохранены. Screen reader/другие размеры не проверялись.
Это завершение ранее согласованного цикла концепта; повторная генерация не нужна.

Повторить из этой ветки с новым output и своим SessionId:

```powershell
& 'D:/Projects/boy-scout/scripts/invoke-verify.ps1' -SessionId '<свой-id>' -Command 'node tests/PluginDiscoverySmoke/contribution-errors-installed.mjs artifacts/retry-inline-repeat-new C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/retry-inline-2319-release/git-worktrees'
```
