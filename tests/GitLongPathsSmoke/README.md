# False Deleted with long Windows paths

Focused owned Git fixture, repository `core.longpaths=false`, tracked unchanged,
modified, staged, renamed, actual deleted and untracked paths over MAX_PATH. Reads
actual module Staged/Unstaged/Parent/Base and expanded context. Config/index/HEAD,
refs and retained file bytes must not change. No packages or libraries added.

Production data policy: `GitStatusReader.GitAsync` applies invocation-local
`-c core.longpaths=true` to every read, including raw inventory, patch generation
and expanded context. Do not fix this by hiding Deleted rows, shortening user paths,
changing global/repository config, or duplicating the host capability in a plugin.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session>' -Command 'dotnet run --project tests/GitLongPathsSmoke'
```

`--expect-regression` is Windows-only and must reproduce an existing unchanged long
file falsely Deleted in the unpatched **Parent** reader (while native longpaths
diff excludes it). It is not a PASS mode for the fixed implementation.

Installed read-only visible Chrome: target JSON `{ "projectId": "...", "directory":
"C:\\..." }`, new output directory. `--before` requires actual phantom deletions;
after repair must exactly match native longpaths Git inventory. No API mutations,
model calls, stage/unstage, user config writes or index refresh. Wide/narrow/125%,
then maximized final screenshot. The UI's view-only selection lives in the fresh
browser context, not the user's existing browser storage.

Short replay from the repository root (new evidence directory each time):
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/GitLongPathsSmoke/verify-installed.ps1`.
Default target is the user's selected35158; override `-Target`/`-Output` if needed.
An agent must pass its stable `-SessionId`; never run this wrapper inside verify.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session>' -Command 'node tests/GitLongPathsSmoke/installed.mjs artifacts/git-long-paths-target-35158.json artifacts/git-long-paths-installed-<new-id>'
```
