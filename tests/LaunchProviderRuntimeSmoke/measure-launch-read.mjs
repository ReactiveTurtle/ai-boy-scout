import assert from 'node:assert/strict';
import { mkdir, appendFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = 'C:\\projects\\service-management\\.worktrees\\34756';
const endpoints = [
  ['catalog', `/api/plugins/git-worktrees/projects/${project}/catalog`],
  ['application', `/api/projects/${project}/worktree/application?${new URLSearchParams({ directory })}`],
];
const samples = [];
for (let iteration = 0; iteration < 5; iteration++) {
  for (const [name, path] of endpoints) {
    const started = performance.now();
    const response = await fetch(base + path, { signal: AbortSignal.timeout(20000), cache: 'no-store' });
    const headersMs = performance.now() - started, data = await response.json();
    const sample = { at: new Date().toISOString(), name, iteration, status: response.status, headersMs, totalMs: performance.now() - started,
      serverObservedAt: data.observedAt, serviceStates: data.services?.map(service => ({ name: service.name, state: service.state })) };
    samples.push(sample); await appendFile(join(output, 'samples.jsonl'), JSON.stringify(sample) + '\n');
    assert.ok(response.ok, `${name}: HTTP${response.status}`);
  }
}
const summary = Object.fromEntries(endpoints.map(([name]) => {
  const values = samples.filter(sample => sample.name === name).map(sample => sample.totalMs).sort((a, b) => a - b);
  return [name, { samples: values.length, minMs: values[0], medianMs: values[Math.floor(values.length / 2)], maxMs: values.at(-1), firstMs: samples.find(sample => sample.name === name).totalMs }];
}));
await writeFile(join(output, 'result.json'), JSON.stringify({ fixture: false, writes: false, directory, scope: 'Installed HTTP read path only; not a Start/Stop/readiness benchmark.', summary }, null, 2));
console.log(JSON.stringify(summary, null, 2));
