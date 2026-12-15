# Project plugins smoke

Actual trusted DLL packages, SQLite migrations and isolated Git repositories; explicit external global/project installation, HTTP GET/POST guards, two-project ownership/isolation, dependencies, global disable, Origin, restart and re-enable. Optional visible maximized Google Chrome covers the real settings UI, delayed loading/save failure, other project, already-open tab updates, reload, no legacy fallback and wide/narrow typography. Settings operations must not change Git data.

Backend fixture explicitly uses isolated-v1, shared JSON results and the actual private
host lifetime. Removing ordinary host workers before discovery must not remove
IsolatedPluginLifetime afterwards. Metadata/UI-only dependencies keep their default path.

From repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish tests/Fixtures/ProjectOwnedPlugin/ProjectOwnedPlugin.csproj -c Debug -o artifacts/project-owned-plugin; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/ProjectPluginsSmoke -- --browser'
```

Browser script: `tests/ProjectPluginsSmoke/browser.mjs`. Receives base URL, two owned fixture project IDs/directories and output from the host. Evidence: `artifacts/project-plugins/<fixture-id>/`. This test never mutates installed/user projects.

VM/service and race checks: `node tests/ProjectPluginsSmoke/view-model.cjs` inside the same verification wrapper.

`install-packages.ps1` calls the production snapshot/install helper on fixture-only source and destination directories: no package code during preparation, source hashes unchanged, new-ID atomic move, global/project metadata, duplicate/nested-stage/forged metadata/empty GUID/reparse refusal and tampered staged binding rejection. The HTTP host loads the resulting real DLL after installation and again after restart. Foreign and unscoped GET/POST must not reach its handler; settings cannot claim another project's package. Invalid metadata fails closed; dependencies cannot cross project ownership. Browser checks exact context, owner disable/re-enable and **no JS import** in another project or a direct unscoped extension page.

This does not install a test package into the user's application, exercise UAC with external-package parameters, update an existing external package, run ServiceManagement or prove AI authoring. The standard production update/restart and installed read-only checks are separate.

Installed read-only check after the standard full update:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/ProjectPluginsSmoke/installed.mjs'
```

`tests/ProjectPluginsSmoke/installed.mjs` verifies installed Host/ModuleContracts DLL hashes against the Release build, requires the new ownership projection and compares real API state with every project's settings UI in visible Chrome. It blocks API writes and confirms unchanged preferences. Evidence: `artifacts/project-plugins/installed/result.json`. It deliberately does not toggle settings or install fixture packages in user projects; mutation/external installation/restart cases use the isolated fixture above.

After the shared native-process extraction it also checks `Common.Processes.dll` identity and reads existing task application statuses (no start/stop). During the opt-in backend development, `--expect-launch-uninstalled` additionally verifies that a normal update did not install the new `application-launch` package. Omit that assertion after a later explicit user-authorized installation.

## Compact settings/search/filter UI

`dotnet run --project tests/ProjectPluginsSmoke -- --settings-ui` uses the same isolated
DLL/HTTP/SQLite/Git fixture, but runs `settings-browser.mjs` rather than the broad historical
worktree browser script. Publish prerequisites and build are the same as above. Targeted
Chrome checks: initial delayed loader without fabricated counters, effective-state filters,
case-insensitive search, empty search/reset, keyboard focus, configured switch vs unavailable
dependency, failed/delayed save without optimistic state, recovery retaining search, real
fixture toggle, long Russian labels, empty catalog, wide/maximized and native narrow window,
125% root text and reduced motion. Long/empty display data are explicitly intercepted only in
the isolated browser; not written to its DB or to any user project. VM regressions are in the
maintained `view-model.cjs`.

Installed read-only targeted check, after the standard static UI deploy, from repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<unique-session-id>' -Command 'node tests/ProjectPluginsSmoke/settings-browser.mjs --installed artifacts/project-plugins-settings-installed'
```

This mode blocks all API writes, compares the actual project's settings before/after and
only manipulates local search/filter/window state. It does not mock installed data, toggle
plugins, install packages or start/stop applications. Evidence/snapshots and
`settings-ui-result.json` are saved to the explicit output directory; `plugins-wide.png`
and `plugins-narrow.png` capture the real window scrolled to the feature; long-label
screenshots scroll that exact row into view (no clipped tall-element captures).
Visible Chrome uses `--start-maximized` and `viewport:null` throughout;
the narrow check resizes the real browser window, not an artificial viewport.

The installed wrapper only holds lifecycle then build/test locks to prevent a concurrent
publication during the read-only check; it does not deploy or restart the app. Result
coverage flags distinguish isolated toggle/error/long-label scenarios from installed reads.
