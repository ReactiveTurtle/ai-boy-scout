// Compatibility entry point: the legacy metadata panel was replaced by actual Git status.
import { spawnSync } from 'node:child_process';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
if (process.argv.includes('--live')) {
  await import('../TaskGitStatusSmoke/browser.mjs');
} else {
  const result = spawnSync('dotnet', ['run', '--project', 'tests/TaskGitStatusSmoke', '-c', 'Release', '--', '--browser'], { stdio: 'inherit' });
  if (result.error) throw result.error;
  process.exitCode = result.status ?? 1;
}
