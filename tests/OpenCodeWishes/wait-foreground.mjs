import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout } from 'node:timers/promises';

// Attended only. Never activates/resizes a window or relaxes the pointer guard.
export async function waitForeground(terminal, proof) {
  if (!process.argv.includes('--wait-foreground')) return;
  const path = join(proof, 'foreground.json'), deadline = Date.now() + 60000;
  do {
    await terminal('Inspect', '-Output', path);
    const value = JSON.parse(await readFile(path, 'utf8'));
    if (value.maximized && value.window === value.foreground) return;
    await setTimeout(500);
  } while (Date.now() < deadline);
  assert.fail('Select the owned maximized Wish41 fixture window; foreground/desktop guards remain required');
}
