// Compatibility entry point after the list moved from Angular into git-worktrees.
// Persistence/background assertions are now native: tests/BackgroundSnapshotsSmoke.
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
import('../BackgroundSnapshotsSmoke/catalog-model.mjs').catch(error => { console.error(error); process.exitCode = 1; });
