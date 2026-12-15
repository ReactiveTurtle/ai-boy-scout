# Generic host-controlled shared-library policy

Parent executes (this subagent does not build/test/deploy):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginSharedLibrariesSmoke/run.ps1'
```

Builds fixed owned test libraries, a private plugin and a plain plugin, then uses real
PluginCatalog/HTTP/isolated scopes and six collection-checked reloads. No EF dependency,
production writes or arbitrary source/package activation. `Owned.Common` is a fixed
fixture library with package version10.0.10 and deliberately different AssemblyVersion
10.0.0.0. Its project dependency metadata is marked package data only in owned fixture
copies; that is not a compiler/runtime grant for author-supplied references.

Checks:
- plain packages with and without a registered policy;
- no-policy private common identity despite the same library being present in Default;
- explicit Default common identity, while an unapproved transitive library and private
  plugin state/services/request scopes stay private;
- private/generic/SDK anchors, duplicates and incorrect host package patch refused;
- missing/mismatched/ambiguous/duplicate/oversized dependency metadata and missing asset
  refused before the author's constructor marker;
- an unapproved transitive helper missing from the package (including removed dependency
  claims), ambiguous/non-flat private copies, mismatched helper version or external
  localPath refused before constructor rather than promoted through Default;
- a real ASP.NET shared-framework `MemoryCache` reference continues to use its actual
  framework binding without demanding a private package copy or matching name prefixes;
- completed HTTP snapshots do not retain private state across six reloads.

Standalone reproduction preserving the helper's dependency declaration and root copy:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<parent-session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginSharedLibrariesSmoke/unbundled-helper.ps1'
```

The `.cs.txt` probe is copied to a fresh owned project by its runner, so adding/editing
it cannot alter an in-flight main smoke compile. Evidence is saved as
`artifacts/plugin-shared-unbundled/<run>/scenario/unbundled-helper-result.json`.

The original actual GitChanges package must independently pass its existing HTTP/worker/
import/guard/6collections fixture against the host EF policy. Generic PASS cannot prove
that EF has no additional static/cache roots or authorize rollout. Library package/version
metadata is a compatibility claim, not cryptographic provenance or permission to install.
