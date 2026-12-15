# GitLab comments: повторный запуск проверок

## Общий экран1.10.0

Текущая точка входа — worktree → «Замечания», contribution `worktree.remarks`.
Совместная source/installed проверка и команды:
`tests/CommentReviewWorkflowSmoke/README.md` (`--browser --unified` и
`unified-installed.mjs`). Старые installed helpers, нажимающие отдельную кнопку
«GitLab review», относятся к UI1.9.0 и не подтверждают общий экран1.10.0; не открывайте
legacy viewer в обход нового размещения/disabled guard ради их PASS.
Изолированные source scripts с собственным `tg-gitlab-comments` fixture остаются
проверками исходных действий/guards/renderer, не installed-navigation proof.

Из корня `D:\Projects\boy-scout`, со своим уникальным SessionId.
Браузерные сценарии запускают видимый Google Chrome, развёрнутый без искусственного
viewport; narrow проверяется изменением настоящего окна.

Подготовка isolated пакета (не установка в приложение):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet publish src/Plugins/GitLabComments/GitLabComments.Plugin.csproj -c Debug -o artifacts/plugins-development/gitlab-comments; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; Copy-Item src/Plugins/GitLabComments/plugin.json artifacts/plugins-development/gitlab-comments/plugin.json -Force; node scripts/build-plugin-ui.mjs artifacts/plugins-development --package src/Plugins/GitLabComments'
```

Выбор точного исходного кода и operational Chrome сценарий:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/GitLabCommentsPluginSmoke/comment-code-test.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node tests/GitLabCommentsPluginSmoke/comment-syntax-test.mjs; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/GitLabCommentsPluginSmoke -- --independent --comment-source --browser }'
```

После разбора — принятие и исправление через настоящий host/SQLite/assignment driver:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/GitLabCommentsPluginSmoke -- --implementations --browser'
```

Исполнитель в этой проверке **controlled**: реально изменяет только fixture-файлы
`fix-targets/d-1.cs`, `d-5.cs`, `d-6.cs`, сохраняя `human-note.txt`. Это проверка
маршрута/guards/recovery, не качества исправления, сгенерированного провайдером.
Пользовательский worktree и настоящий GitLab не изменяются.

Полный профиль параллельных карточек (отдельно от focused source):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/GitLabCommentsPluginSmoke -- --independent --browser'
```

Видимая рабочая панель без вложенных настроек и тихая актуализация:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/GitLabCommentsPluginSmoke -- --independent --review-controls --browser'
```

Сценарий `review-controls-browser.mjs`: задержанный профиль не скрывает остальные
действия, выбор истории readonly, поздняя история не подменяет текущую,
background refresh сохраняет черновик/данные/время, ошибка не меняет последний
успех; preview не запускает ИИ, start требует confirm, reload сохраняет ход,
stop отменяет остаток. Всё с побочными эффектами — только isolated fixture.

Read-only проверка уже установленного приложения и реального MR из
`artifacts/gitlab-comments/installed/target.json`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/GitLabCommentsPluginSmoke/compact-installed.mjs --syntax'
```

Для UI-only выкладки при неизменном backend плагина можно явно добавить
`--ui-only`: зависимые DLL сверяются с установленным host, не с новой посторонней
Release-сборкой общих контрактов. Backend/source самого плагина, manifest и
served bundle проверяются так же строго. Результат помечается
`identityMode=UI-only-on-installed-host`; это не PASS новой backend-сборки.

Она требует совпадения установленного пакета/served bundle с подготовленным,
не запускает ИИ, блокирует мутации API, проверяет неизменность review IDs/marks.
Результаты и скриншоты: isolated — `artifacts/gitlab-comments/<run-id>`,
installed — `artifacts/gitlab-comments/installed-compact`.
