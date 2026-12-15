# Project AI profiles smoke

Из корня репозитория, с уникальным стабильным SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node scripts/build-plugin-ui.mjs artifacts/project-ai-defaults/plugin-ui; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/ProjectAiProfilesSmoke -- --browser'
```

`Program.cs`: isolated SQLite migrations/restart; project/plugin/purpose/worktree
inheritance and resets; concurrent first-save/CAS, invalid catalog selection,
Origin, project ownership, disablement/dependencies for HTTP and backend SDK.
No model session, Git or user DB actions are performed. Fake catalog throws if
anything except model listing is invoked.

`browser.mjs`: visible maximized Google Chrome, viewport:null; real Angular settings
and real guarded profile endpoints. Loading/reduced-motion, save/reload, save failure
with draft preservation, stale version reconciliation, wide/narrow/large text.
The explicit fixture page mounts the actual shared Lit selector and commit consumer:
independent overrides, reload/reset, effective model payload and original pending pair.
Application/automation metadata are inert display fixtures; commit transport is stubbed
and does not create a Git commit. Screenshots/results: `artifacts/project-ai-defaults/<run>/`.

`capture-settings.mjs` in `.agent-work/tasks/project-ai-defaults/` is the saved read-only
installed-app capture used for the design and final operational screenshots. It never
writes project settings. Tests do not claim a real paid AI execution.

Установленный экземпляр (только чтение всех проектов и plugin profile endpoints,
настоящий UI, wide/narrow/125%, без изменения дефолтов и overrides):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'node tests/ProjectAiProfilesSmoke/installed.mjs'
```

Чистая регрессия UI-controller: `node tests/ProjectAiProfilesSmoke/controller.mjs`
внутри того же verify wrapper.
