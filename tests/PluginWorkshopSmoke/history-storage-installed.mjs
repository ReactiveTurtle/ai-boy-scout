import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile, appendFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { createHash } from 'node:crypto';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [mode, directory, base = 'http://127.0.0.1:5207'] = process.argv.slice(2);
assert(['capture', 'verify'].includes(mode)); assert(directory, 'Use one explicit evidence directory for before/after.');
assert.equal(new URL(base).hostname, '127.0.0.1');
const output = resolve(directory); await mkdir(output, { recursive: true });
async function get(path) {
  await appendFile(join(output, mode + '-steps.log'), new Date().toISOString() + ' GET ' + path + '\n');
  let response;
  try { response = await fetch(base + path, { signal: AbortSignal.timeout(45000) }); }
  catch (error) { throw new Error('GET failed within 45-second bound: ' + path, { cause: error }); }
  assert(response.ok, path + ' returned ' + response.status); return response;
}
const catalog = await (await get('/api/workshop/chats')).json(), snapshots = [];
for (const chat of catalog.items) {
  const path = `/api/workshop/projects/${chat.projectId}/chats/${chat.id}`;
  const view = await (await get(path)).json(), images = [];
  for (const turn of view.turns) for (let index = 0; index < (turn.input.images ?? []).length; index++) {
    const expected = turn.input.images[index];
    const bytes = Buffer.from(await (await get(`${path}/messages/${turn.input.requestId}/images/${index}`)).arrayBuffer());
    const hash = createHash('sha256').update(bytes).digest('hex').toUpperCase();
    assert.equal(hash, expected.sha256); assert.equal(bytes.length, expected.bytes);
    images.push({ requestId: turn.input.requestId, index, sha256: hash, bytes: bytes.length });
  }
  snapshots.push({ projectId: chat.projectId, id: chat.id, title: chat.title,
    turns: view.turns.map(turn => ({ input: turn.input, assignmentId: turn.execution?.id ?? null, rejection: turn.rejection ?? null })), images });
}
if (mode === 'capture') {
  const file = join(output, 'before.json');
  await writeFile(file, JSON.stringify({ catalog, snapshots }, null, 2), { flag: 'wx' });
  console.log(`Captured installed baseline: ${snapshots.length} chats, ${snapshots.reduce((count, item) => count + item.images.length, 0)} images. No API writes. ${output}`);
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  for (const old of before.snapshots) {
    const current = snapshots.find(item => item.id === old.id && item.projectId === old.projectId);
    assert(current, 'An original chat disappeared');
    assert.equal(current.title, old.title);
    for (let index = 0; index < old.turns.length; index++) assert.deepEqual(current.turns[index], old.turns[index], 'Original input/request/assignment/rejection is unchanged');
    for (const image of old.images) assert(current.images.some(item => JSON.stringify(item) === JSON.stringify(image)), 'An original image changed');
  }
  await writeFile(join(output, 'installed-result.json'), JSON.stringify({ passed: true, originalChats: before.snapshots.length, currentChats: snapshots.length,
    originalImages: before.snapshots.reduce((count, item) => count + item.images.length, 0), unavailableLegacySources: catalog.owners.filter(owner => owner.error).length,
    apiWrites: 0, originalIdsInputsImagesPreserved: true }, null, 2));
  console.log('PASS installed original chat UUIDs/input/assignment/image bytes match the saved baseline. ' + output);
}
