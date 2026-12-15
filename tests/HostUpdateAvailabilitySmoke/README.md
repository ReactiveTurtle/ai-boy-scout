# Host update: prepare before stop

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/HostUpdateAvailabilitySmoke/verify.ps1; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginImportSnapshotsSmoke/updater-contract.ps1; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginPackageUpdateSmoke/interrupted-stop.ps1'
```

Executes the actual prepare entrypoint and extracted installer prepare/stop/copy/start/
recovery blocks on owned directories. Native npm/dotnet builds, scheduled tasks and
application callbacks are **fixture fakes**. Only the fixture root and free TCP port
are substituted in the publication block. It never updates/stops the production app.

Checks UI-build failure, host-build failure, incomplete output and unexpected plugins
all leave the old installation running and unchanged, with no stop attempt. Success
orders build → prepared → stop → copy → start → readiness, preserves plugin data and
forbids compilation after stop. The prepare entrypoint rejects installed, nested,
ancestor and pre-existing outputs. Existing import and interrupted-stop checks stay
part of the regression chain.

Evidence: `artifacts/host-update-availability/<UUID>/result.json`.
This verifies installer orchestration, not a real compiler or real HTTP readiness;
the actual standard updater is checked separately on the running installation.

## Explicit real update with HTTP observation

Run outside wrappers (the child invokes the standard updater, which owns both locks):

```powershell
node tests/HostUpdateAvailabilitySmoke/observe-installed.mjs '<свой-id>'
```

This command **updates the local host**. It first requires healthy API/UI and an
error-free plugin catalog, samples API/UI while the standard command waits/builds/
publishes, and checks the final catalog has the same plugin versions/ownership.
Every HTTP sample and the updater output are retained under
`artifacts/host-update-availability/installed-<UUID>/`. Polling is not proof of no
sub-interval outages; this is HTTP operational verification, not browser testing.
