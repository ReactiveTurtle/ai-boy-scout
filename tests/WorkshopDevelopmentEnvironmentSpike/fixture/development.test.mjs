import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile, writeFile, access } from 'node:fs/promises';
import { networkInterfaces } from 'node:os';
import { value } from './generated.mjs';

test('ordinary npm script runs against writable plugin workspace and read-only SDK', async () => {
  assert.equal(process.getuid(), 1000);
  assert.equal(value, 42);
  assert.equal(await readFile('/sdk/core-canary.txt', 'utf8'), 'owned-core-canary-unchanged');
  await assert.rejects(writeFile('/sdk/core-canary.txt', 'forbidden'), { code: 'EROFS' });
  await assert.rejects(writeFile('/sdk/new-core-file.txt', 'forbidden'), { code: 'EROFS' });
  await assert.rejects(access('/var/run/docker.sock'), { code: 'ENOENT' });
  await assert.rejects(access('/host'), { code: 'ENOENT' });
  assert(!Object.values(networkInterfaces()).flat().some(address => !address.internal), 'No external interface');
  await writeFile('proof.json', JSON.stringify({ npmScript: true, sdkWriteRefused: true, noHostFilesystem: true,
    noDockerSocket: true, noExternalNetwork: true, generatedSourceValue: value }));
});
