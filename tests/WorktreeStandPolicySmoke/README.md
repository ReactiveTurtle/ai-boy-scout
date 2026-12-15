# Обязательный стенд Service Management

Из корня boy-scout, с уникальным стабильным SessionId своей сессии:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId manual-stand-policy-<unique> -Command 'dotnet run --project tests/WorktreeStandPolicySmoke'
```

Проверяет общее правило шаблона, шесть критериев этапов, бюджет 27 КБ, lossless Markdown, настоящий HTTP/SQLite, versioned PUT, stale 409, идемпотентность, сохранность моделей/переходов/своих правил и исторического run snapshot.

Адресные режимы того же smoke: `--capture <file>` читает установленный built-in процесс с `http://127.0.0.1:5207`, проверяет кандидат и сохраняет snapshot; `--apply <file>` требует совпадения revision/source, применяет только общее правило и шесть критериев через versioned PUT, перечитывает результат. При конкурентной правке остановиться и исследовать новую версию, не перезаписывать её старым snapshot. Capture-файлы могут содержать пользовательские инструкции; держать в локальном каталоге, не публиковать.

Режим apply не обновляет snapshots задач, не меняет approvals и не запускает приложения. Проверка не доказывает будущий прогон агента, готовность Service Management или прохождение Playwright.
