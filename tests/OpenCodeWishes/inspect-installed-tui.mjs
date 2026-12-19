import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), session = process.argv[3];
assert(session?.startsWith('ses_'));
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
const terminal = (action, ...args) => exec('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, ...args], { timeout: 60000 });
const wait = async (test, name) => {
  for (let i = 0; i < 80; i++) {
    const frame = await drive(proof, 'snapshot', name);
    if (test(frame)) return frame;
    await setTimeout(300);
  }
  throw new Error(`Not observed: ${name}`);
};
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', process.cwd(), '-ProofDirectory', proof); launched = true;
  await wait(frame => frame.text.includes('Выбрать задачу /wishes'), 'sidebar');
  await terminal('Capture', '-Output', join(proof, 'sidebar.png'));
  // Compare both supported host-sidebar states against real native screenshots;
  // an offscreen contribution in a renderer snapshot is not visual proof.
  await drive(proof, 'sidebar');
  await terminal('Capture', '-Output', join(proof, 'toggled-sidebar.png'));
  await drive(proof, 'sidebar');
  await terminal('Capture', '-Output', join(proof, 'restored-sidebar.png'));
  await drive(proof, 'open');
  await drive(proof, 'enter');
  await wait(frame => frame.text.includes('Подробности задачи'), 'panel');
  await terminal('Capture', '-Output', join(proof, 'panel.png'));
  await writeFile(join(proof, 'result.json'), JSON.stringify({ inspectedInstalled: true, session, promptsSent: 0, screenshots: ['sidebar.png', 'panel.png'] }, null, 2));
} finally { if (launched) await terminal('Close'); }
