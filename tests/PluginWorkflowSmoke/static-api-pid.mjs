import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.env.TODOGRAPH_PRESERVATION_OUTPUT ?? 'artifacts/plugin-workflow/itr012-preservation'); await mkdir(output, { recursive: true });
const raw = execFileSync('powershell.exe', ['-NoProfile', '-Command', 'Get-NetTCPConnection -LocalPort 5207 -State Listen | Select-Object -ExpandProperty OwningProcess -Unique'], { encoding: 'utf8', windowsHide: true });
const ids = [...new Set(raw.trim().split(/\s+/).map(Number))]; assert.equal(ids.length, 1); assert(Number.isInteger(ids[0]) && ids[0] > 0);
if (process.argv.includes('--before')) { await writeFile(join(output, 'api-pid-before.json'), JSON.stringify({ pid: ids[0] })); console.log('Recorded installed API PID before UI-only deployment: ' + ids[0]); }
else { const saved = JSON.parse(await readFile(join(output, 'api-pid-before.json'), 'utf8')); assert.equal(ids[0], saved.pid, 'API PID changed during static deployment'); await writeFile(join(output, 'api-pid-result.json'), JSON.stringify({ passed: true, pid: ids[0], apiNotRestarted: true })); console.log('PASS UI-only deployment: installed API PID unchanged: ' + ids[0]); }
