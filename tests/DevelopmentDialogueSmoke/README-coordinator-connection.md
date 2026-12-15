# Существующая сессия становится координатором

Из `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/DevelopmentDialogueSmoke/verify-coordinator.ps1 -Browser -NormalChrome'
```

Скрипт собирает development-chat в новый собственный output, не в installed каталог,
и проверяет actual isolated plugin HTTP, EF/SQLite, coordinator/admission, restart.
Модель/native provider и AInbox заменены controlled wire fixtures; это не live proof.
Обычный видимый Google Chrome, отдельный профиль, `--start-maximized`, `viewport:null`.
Узкое окно меняется через CDP размерами окна;125% — увеличением корневого шрифта.
Подключение CDP и навигация имеют bounded readiness budget60сек: fresh standalone
Chrome/Playwright connect+navigation измеренно занимал40.8сек. Это не смена браузера,
не отключение защит и не увеличение сроков product assertions. Диагностика — ITR-005.

Сохраняемые сценарии: `CoordinatorConnectionChecks.cs`, расширенные `Program.cs`/`Wire.cs`,
`coordinator-browser.mjs`. Проверяются explicit role consent, та же native session,
no-model/no-create attach, deny-all/role instructions до Ready, history boundary без
угадывания автора, direct-send denial, AInbox repair/recovery/defer/resume и lost
response без повторного PATCH, единый composer/draft/reload/независимая ошибка истории,
wide/narrow/125% и прокрутка/фокус подтверждения без нажатия.

Срез1.2.1 (согласованные пункты концепта): иконка предупреждения с сохранением
полного текста, видимые подписи «Сессия / Worktree / Модель», primary-кнопка
с контрастной заливкой. Regression проверяет busy preview с длинными значениями
без side effects, отсутствие обрезания сведений/предупреждения, тот же attach/recovery
сценарий. Никаких новых live model calls и автоматического подключения рабочих чатов.

Артефакты: `artifacts/development-dialogue/<run-id>/`, включая
`coordinator-browser-result.json` и PNG `coordinator-connect-*`/`coordinator-connected-*`.
При сбое — `coordinator-browser-failure.json`; не считать build/DOM доказательством UI.

## Один opt-in native вопрос

Только после отдельного согласия на один model call:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --configuration Release --project tests/DevelopmentDialogueSmoke -- --coordinator-native <точный-source-session-id> <точный-authorization-id>'
```

Из source session читается только выбранная модель. Рабочие chats не меняются.
В собственном Temp/Git-каталоге создаётся owned native template; поддержанным API
import готовится новая собственная внешняя сессия с историческим user marker и idle,
без предыдущего вызова модели. После explicit role adoption через actual gateway
задаётся **один** вопрос о коде из старой истории, которого нет в новом product input.
Проверяются same-session answer/deny-all/no tools/no assignments, provenance/model,
тот же product RequestId без повторного ввода. Хранилище/проекты fixture изолированы.

Перед запуском модели создаётся one-shot fence
`artifacts/coordinator-model-attempt-<authorization-id>.json` через CreateNew.
Не удалять/менять его и не подставлять новый ID ради повтора неизвестного исхода.
Нет import capability — явный blocker до model call, не скрытый второй seed prompt.
Только доказанные свои idle sessions удаляются; неизвестно выполняющаяся сохраняется
для адресного восстановления. Никаких Telegram grants/production DB тестов здесь нет.

Native evidence: `artifacts/coordinator-native-<run-id>/`; наличие скрипта не означает
разрешение на его запуск или PASS. Installed readonly preview после разрешённого
обновления — `tests/ExternalChatSessionsSmoke/installed-browser.mjs`, версия1.2.1:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/ExternalChatSessionsSmoke/installed-browser.mjs <точный-session-id-этого-worktree> --normal-chrome'
```

Не делает attach/role change/prompts/API writes в приложении пользователя.
