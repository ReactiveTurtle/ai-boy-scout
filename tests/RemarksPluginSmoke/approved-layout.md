# Согласованный UI-концепт worktree/замечаний

Из корня `D:\Projects\boy-scout`, для этой сессии:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId commit-status-ui-c83a6f -Command 'node tests/RemarksPluginSmoke/approved-layout-installed.mjs artifacts/commit-status-ui/redesign/target.json artifacts/commit-status-ui/redesign/repeat-layout'
```

Этот сохранённый сценарий открывает видимый Google Chrome с `--start-maximized`,
`viewport:null`, затем меняет реальный размер окна на520px и размер текста на125%.
Проверяет шапку/навигацию, footer times, доступность профиля и guarded launch,
вычисленные размеры текста, отсутствие clipping/overflow. Чтение реального
приложения защищено тем же addressed read-only guard, что existing installed.mjs:
GET/HEAD/OPTIONS и exact line-evidence POST выбранного project/directory; другие
записи и внешняя сеть запрещены. Не менять профиль/подписку/комментарий ради PASS.

Для другого registered worktree передайте свой JSON с `projectId`/`directory`.
`PLAYWRIGHT_MODULE` может задать абсолютный путь к `playwright/index.mjs`;
`TODOGRAPH_URL` — loopback URL приложения. Для новой агентской сессии замените
SessionId на её собственный. Сценарий не собирает и не обновляет приложение.

Полная read-only проверка настоящих карточек/фильтров/истории:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId commit-status-ui-c83a6f -Command 'node tests/RemarksPluginSmoke/installed.mjs --target artifacts/plugin-discovery/installed-target-89b3.json --output artifacts/commit-status-ui/redesign/repeat-history'
```

Для неё output должен быть новым. Если у выбранного worktree нет замечаний,
результат честно PARTIAL, не доказательство карточек. Исторический target использует
настоящий registered34760 worktree; это не переключение разработки на эту задачу.

Финальные evidence26.11.2026:

- layout PASS: `artifacts/commit-status-ui/redesign/final-layout-c83a6f/`;
- real cards installed PASS: `artifacts/commit-status-ui/redesign/final-history-c83a6f/`;
- generic fixture PASS: `artifacts/commit-status-ui/redesign/generic-fixture-pass-c83a6f/`;
- actual owner APIs/controlled native+GitLab/unified Chrome PASS:
  `artifacts/comment-review-workflow/355ba4d009c6422194b13dddedbe6717/`.

Installed versions: remarks1.0.1, git-changes1.1.1, gitlab-comments1.10.4,
git-commit1.2.4. Снимки checked wide/narrow/125% просмотрены исполнителем.
Поведение платных моделей и production write-actions этим UI-срезом не проверялось;
в write-capable fixture все действия ограничены отдельными тестовыми данными.
