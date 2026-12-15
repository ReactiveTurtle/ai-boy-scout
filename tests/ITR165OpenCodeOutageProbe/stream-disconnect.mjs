import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { createServer } from 'node:http';
import { mkdir, writeFile, rm } from 'node:fs/promises';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

async function json(url, options = {}) {
  const response = await fetch(url, { ...options, signal: AbortSignal.timeout(5000) });
  assert(response.ok, `${response.status} ${url}`);
  return response.status === 204 ? null : response.json();
}
if (process.argv[2] === '--client') {
  const [base, directory, encoded, mode] = process.argv.slice(3);
  const sessions = JSON.parse(encoded);
  void fetch(base + '/global/event').then(async response => {
    const reader = response.body.getReader();
    while (!(await reader.read()).done) { /* Drain the real event subscription. */ }
  }).catch(error => console.error('event:', error.message));
  if (mode === 'prompt') {
    for (const session of sessions) await json(`${base}/session/${session}/prompt_async?directory=${encodeURIComponent(directory)}`, {
      method: 'POST', headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ model: { providerID: 'probe', modelID: 'model' }, parts: [{ type: 'text', text: 'Return the requested test response without tools.' }] }),
    });
  }
  console.log('CLIENT_READY');
  setInterval(() => {
    for (const session of sessions) void json(`${base}/session/${session}/message?directory=${encodeURIComponent(directory)}`).catch(() => {});
    for (const endpoint of ['permission', 'question', 'session/status']) void json(`${base}/${endpoint}?directory=${encodeURIComponent(directory)}`).catch(() => {});
  }, 500);
  await new Promise(() => {});
}

assert(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use the shared verification lock');
const root = resolve('artifacts', 'itr165-stream', crypto.randomUUID());
const home = resolve(root, 'home');
await mkdir(home, { recursive: true });
const children = [];
let modelCalls = 0;
let completedStreams = 0;
let abortedStreams = 0;
const model = createServer(async (request, response) => {
  const chunks = [];
  for await (const chunk of request) chunks.push(chunk);
  const body = JSON.parse(Buffer.concat(chunks).toString());
  assert(request.url.endsWith('/chat/completions'), request.url);
  modelCalls++;
  if (!body.stream) {
    response.setHeader('content-type', 'application/json');
    response.end(JSON.stringify({ id: 'probe', object: 'chat.completion', created: 1, model: 'model',
      choices: [{ index: 0, message: { role: 'assistant', content: 'Probe title' }, finish_reason: 'stop' }], usage: { prompt_tokens: 1, completion_tokens: 1, total_tokens: 2 } }));
    return;
  }
  response.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-cache' });
  const id = 'probe-' + modelCalls;
  const send = (delta, finish = null) => response.write('data: ' + JSON.stringify({ id, object: 'chat.completion.chunk', created: 1,
    model: 'model', choices: [{ index: 0, delta, finish_reason: finish }] }) + '\n\n');
  send({ role: 'assistant', content: '' });
  response.on('close', () => { if (!response.writableEnded) abortedStreams++; });
  await new Promise(resolve => setTimeout(resolve, 15000));
  if (!response.destroyed) {
    send({ content: 'PROBE_COMPLETE' }); send({}, 'stop'); response.end('data: [DONE]\n\n'); completedStreams++;
  }
});
await new Promise(resolve => model.listen(0, '127.0.0.1', resolve));
const config = { $schema: 'https://opencode.ai/config.json', model: 'probe/model', small_model: 'probe/model',
  enabled_providers: ['probe'], permission: 'deny', snapshot: false, lsp: false, formatter: false, autoupdate: false, plugin: [],
  provider: { probe: { npm: '@ai-sdk/openai-compatible', name: 'Local outage probe',
    options: { baseURL: `http://127.0.0.1:${model.address().port}/v1`, apiKey: 'local-test-only' },
    models: { model: { name: 'Probe', tool_call: false, limit: { context: 64000, output: 4096 } } } } } };
const configPath = resolve(home, 'opencode.json');
await writeFile(configPath, JSON.stringify(config));
let server;
try {
  // Ask the OS for an unused ephemeral port, never the production 4096 listener.
  const reservation = createServer();
  await new Promise(resolve => reservation.listen(0, '127.0.0.1', resolve));
  const port = reservation.address().port;
  await new Promise(resolve => reservation.close(resolve));
  const base = `http://127.0.0.1:${port}`;
  server = spawn(process.argv[2], ['serve', '--hostname', '127.0.0.1', '--port', String(port)], {
    cwd: root, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'], env: { ...process.env,
      HOME: home, USERPROFILE: home, XDG_CONFIG_HOME: resolve(home, 'config'), XDG_DATA_HOME: resolve(home, 'data'),
      XDG_CACHE_HOME: resolve(home, 'cache'), XDG_STATE_HOME: resolve(home, 'state'), OPENCODE_DB: resolve(home, 'probe.db'),
      OPENCODE_CONFIG: configPath, OPENCODE_CONFIG_CONTENT: JSON.stringify(config), OPENCODE_DISABLE_PROJECT_CONFIG: '1',
      OPENCODE_PURE: '1', OPENCODE_DISABLE_DEFAULT_PLUGINS: '1', OPENCODE_DISABLE_EXTERNAL_SKILLS: '1',
    },
  });
  children.push(server);
  let output = '';
  server.stdout.on('data', data => output += data);
  server.stderr.on('data', data => output += data);
  await until(async () => { try { return (await json(base + '/global/health')).healthy; } catch { if (server.exitCode !== null) throw new Error(output); return false; } }, 45);
  const sessions = [];
  for (let index = 0; index < 2; index++) {
    const session = await json(base + '/session?directory=' + encodeURIComponent(root), {
      method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ title: 'Isolated streaming probe ' + index }),
    });
    sessions.push(session.id);
  }
  const owner = client('prompt');
  await ready(owner);
  await until(() => modelCalls >= 2, 45);
  assert((await json(base + '/global/health')).healthy);
  await new Promise(resolve => setTimeout(resolve, 2000));
  owner.kill('SIGKILL');
  await exited(owner);
  const replacement = client('read');
  await ready(replacement);
  const start = Date.now();
  let healthy = 0;
  while (Date.now() - start < 25000) {
    assert((await json(base + '/global/health')).healthy, 'Server health stopped during active stream/client replacement');
    healthy++;
    await new Promise(resolve => setTimeout(resolve, 1000));
  }
  for (const session of sessions) {
    const messages = await json(`${base}/session/${session}/message?directory=${encodeURIComponent(root)}`);
    assert(messages.some(message => message.info.role === 'assistant' && message.info.time?.completed &&
      message.parts.some(part => part.type === 'text' && part.text.includes('PROBE_COMPLETE'))), 'Active turn did not complete after its original client exited');
  }
  assert.equal(abortedStreams, 0, 'Client exit aborted the model stream');
  assert.equal(completedStreams, 2, 'Missing or duplicated model stream');
  console.log(`PASS: actual OpenCode stayed HTTP-healthy for ${healthy} samples while two local AI-SDK streams continued across forced client exit/SSE disconnect and replacement; two original turns completed, zero model-stream aborts.`);

  function client(mode) {
    const child = spawn(process.execPath, [fileURLToPath(import.meta.url), '--client', base, root, JSON.stringify(sessions), mode], { stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });
    children.push(child); child.stderr.on('data', data => process.stderr.write(data)); return child;
  }
} catch (error) {
  console.error(`Probe failed: modelCalls=${modelCalls}, completed=${completedStreams}, aborted=${abortedStreams}`);
  throw error;
} finally {
  for (const child of children.reverse()) {
    if (child.exitCode === null && child.signalCode === null) { child.kill('SIGKILL'); await exited(child); }
  }
  model.closeAllConnections(); await new Promise(resolve => model.close(resolve));
  await rm(root, { recursive: true, force: true });
}
async function ready(child) {
  let output = '';
  await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('Client startup timed out: ' + output)), 45000);
    child.on('exit', code => { clearTimeout(timer); reject(new Error('Client exited: ' + code + ' ' + output)); });
    child.stdout.on('data', data => { output += data; if (output.includes('CLIENT_READY')) { clearTimeout(timer); resolve(); } });
  });
}
async function exited(child) { if (child.exitCode !== null || child.signalCode !== null) return; await new Promise(resolve => child.once('exit', resolve)); }
async function until(condition, seconds) {
  const start = Date.now();
  while (!await condition()) { assert(Date.now() - start < seconds * 1000, 'Probe condition timed out'); await new Promise(resolve => setTimeout(resolve, 200)); }
}
