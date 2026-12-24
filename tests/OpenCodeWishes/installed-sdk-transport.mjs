// Bounded POST-INSTALL TEST transport, not a production client or lifecycle owner.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { setTimeout as pause } from 'node:timers/promises';

// Resolve the existing import-only package via its declared public import exports.
// No require-condition guess, installation, discovery or client creation on import.
export async function loadInstalledSdk() {
  const root = new URL('../../opencode/plugins/wishes/node_modules/@opencode/client/', import.meta.url);
  const manifest = JSON.parse(await readFile(new URL('package.json', root), 'utf8'));
  assert.equal(manifest.name, '@opencode/client'); assert.equal(manifest.version, '2.2.7');
  const modules = [];
  for (const key of ['.', './service']) {
    const entry = manifest.exports[key].import;
    assert.equal(typeof entry, 'string'); assert(entry.startsWith('./'));
    const url = new URL(entry, root); assert(url.href.startsWith(root.href));
    modules.push(await import(url.href));
  }
  const [{ OpenCode }, { Service }] = modules;
  assert.equal(typeof OpenCode.make, 'function');
  assert.equal(typeof Service.discover, 'function'); assert.equal(typeof Service.headers, 'function');
  return { OpenCode, Service, version: manifest.version };
}

// A received response and failed evidence persistence are separate facts.
// Carried reply is redacted by the transport and cannot pass rpcEnvelope as PASS.
export class DefinitiveReplyEvidenceError extends Error {
  constructor(reply, identity) {
    super('Definitive SDK reply received; evidence recording failed; STOP, no replay');
    this.name = 'DefinitiveReplyEvidenceError'; this.code = 'EvidenceRecordFailed';
    this.reply = { ...reply, workflowFailed: true }; this.identity = identity;
    this.workflowFailed = true; this.evidencePersisted = false;
  }
}

export const expectedManagedURL = 'http://127.0.0.1:28894';
export const managedSecurityContext = 'official-managed-service-existing-auth';
export function validateManagedDiscoveryPolicy(policy) {
  assert(policy?.mode === 'official-managed-discovery', 'Explicit official-managed-discovery mode required; no discovery');
  assert(policy.expectedURL === expectedManagedURL, 'Explicit approved expected URL28894 required; no discovery');
  assert(policy.acknowledgeDiscoveryBeforeOriginCheck === true,
    'Must acknowledge SDK health probe BEFORE our origin gate, with possible redirects; no discovery');
  assert(policy.securityContext === managedSecurityContext, 'Existing managed-service auth context label required; no discovery');
}

export function createInstalledTransport({ OpenCode, Service, record = async () => {},
  fetch: fetchImpl = globalThis.fetch, now = () => performance.now(), sleep = pause,
  readinessMs = 30000, requestMs = 60000, delayMs = 500 }) {
  let client, identity, connectionPolicy, stopped = false, busy = false, httpStatus;
  const secrets = [];
  const redact = value => JSON.parse(JSON.stringify(value, (key, item) => {
    if (/^(auth|authorization|headers|password|username)$/i.test(key)) return '[REDACTED]';
    return typeof item === 'string' ? secrets.reduce((s, secret) => s.replaceAll(secret, '[REDACTED]'), item) : item;
  }));
  const emit = async event => {
    try { await record(redact({ at: new Date().toISOString(), identity, ...event })); }
    catch { throw fault('EvidenceRecordFailed'); } // Never expose arbitrary sink errors/secrets.
  };
  // Never serialize arbitrary SDK error messages/causes (may contain credentials).
  const ownFaults = new WeakSet();
  const fault = code => {
    const error = Object.assign(new Error(`Installed SDK transport: ${code}; STOP, no replay`), { code });
    ownFaults.add(error); return error;
  };
  const evidenceFallback = error => {
    try { console.log(JSON.stringify({ proof: 'TEST evidence failure', stopped: true, evidencePersisted: false,
      replyReceived: !!error.reply, status: error.reply?.status, secondaryEvidenceFailed: !!error.secondaryEvidenceFailed })); }
    catch { /* The original failure and received reply remain in memory. */ }
  };
  const errorKind = error => ['Transport', 'MalformedResponse', 'UnsupportedContentType', 'UnexpectedStatus'].includes(error?.reason)
    ? error.reason : 'ServiceOrProtocolFailure';
  async function bounded(operation, ms) {
    const controller = new AbortController();
    let timer;
    try {
      return await Promise.race([Promise.resolve().then(() => operation({ signal: controller.signal })),
        new Promise((_, reject) => { timer = setTimeout(() => { controller.abort(); reject(fault('Deadline')); }, ms); })]);
    } finally { clearTimeout(timer); controller.abort(); }
  }
  function checkUrl(endpoint) {
    assert.match(endpoint.url, /^http:\/\/127\.0\.0\.1:\d+$/, 'Only the original local service endpoint is allowed');
    if (identity && endpoint.url !== identity.url) throw fault('InstanceUrlChanged');
    if (endpoint.url !== connectionPolicy.expectedURL) throw fault('UnexpectedManagedUrl');
  }
  function checkInfo(info, url) {
    if (!Number.isSafeInteger(info?.pid) || info.pid <= 0 || typeof info.version !== 'string' || !info.version)
      throw fault('InvalidServerInfo');
    if (identity && (info.pid !== identity.pid || info.version !== identity.version)) throw fault('InstancePidOrVersionChanged');
    if (!identity) identity = Object.freeze({ url, pid: info.pid, version: info.version });
  }
  async function connect(policy) {
    validateManagedDiscoveryPolicy(policy); // BEFORE ANY discover/client/info call.
    assert(!client && !stopped && !busy, 'Connect once; never reconnect'); busy = true;
    connectionPolicy = Object.freeze({ ...policy });
    const deadline = now() + readinessMs;
    try {
      const endpoint = await bounded(() => Service.discover(), readinessMs);
      await emit({ operation: 'discover', available: !!endpoint, mode: policy.mode,
        securityContext: policy.securityContext, originBeforeDiscovery: 'Unsupported',
        initialSdkProbeBeforeOriginGate: true, sdkProbeMayFollowRedirect: true });
      if (!endpoint) throw fault('InitialServiceUnavailable'); // BEFORE any fixture write.
      checkUrl(endpoint);
      if (endpoint.auth) {
        secrets.push(...[endpoint.auth.password, endpoint.auth.username,
          Buffer.from(`${endpoint.auth.username}:${endpoint.auth.password}`).toString('base64')].filter(Boolean));
      }
      const headers = Service.headers(endpoint);
      // Public fetch option captures HTTP status only. ONE fetch, NO retry or fallback.
      client = OpenCode.make({ baseUrl: endpoint.url, headers, fetch: async (url, init) => {
        // A 307/308 redirect must not silently replay a business POST elsewhere.
        const response = await fetchImpl(url, { ...init, redirect: 'error' }); httpStatus = response.status; return response;
      } });
      const remaining = deadline - now(); if (remaining <= 0) throw fault('Deadline');
      const info = await bounded(options => client.server.info(options), Math.min(requestMs, remaining));
      checkInfo(info, endpoint.url);
      await emit({ operation: 'server-info', phase: 'connect', httpMethod: 'GET', path: '/api/info',
        status: httpStatus, pid: info.pid, version: info.version });
      await emit({ operation: 'connected' }); return identity;
    } catch (error) {
      stopped = true; const safe = ownFaults.has(error) ? error : fault(errorKind(error));
      try { await emit({ operation: 'connect-failed', error: safe.message }); }
      catch { safe.secondaryEvidenceFailed = true; evidenceFallback(safe); }
      throw safe;
    } finally { busy = false; }
  }
  async function ready() {
    const deadline = now() + readinessMs;
    for (let attempt = 1; ; attempt++) {
      const remaining = deadline - now();
      if (remaining <= 0) throw fault('ReadinessUnavailable');
      const endpoint = await bounded(() => Service.discover(), remaining);
      await emit({ operation: 'readiness-discover', attempt, available: !!endpoint });
      if (endpoint) {
        checkUrl(endpoint); // Identity mismatch is immediate, never a wait/reconnect.
        try {
          const remaining = deadline - now(); if (remaining <= 0) throw fault('Deadline');
          const info = await bounded(options => client.server.info(options), Math.min(requestMs, remaining));
          checkInfo(info, endpoint.url);
          await emit({ operation: 'server-info', phase: 'readiness', httpMethod: 'GET', path: '/api/info',
            status: httpStatus, pid: info.pid, version: info.version });
          return;
        } catch (error) {
          // Only transient read-only transport unavailability may wait.
          if (error.reason !== 'Transport') throw error;
          await emit({ operation: 'readiness-info-unavailable', attempt, error: 'Transport' });
        }
      }
      if (now() >= deadline) throw fault('ReadinessUnavailable');
      await sleep(Math.min(delayMs, deadline - now()));
    }
  }
  async function request(kind, directory, method, input) {
    assert(client && identity && !stopped && !busy, 'STOP/not connected/concurrent request; no business replay');
    busy = true;
    const path = kind === 'rpc' ? `/api/rpc/boy-scout-wishes/${method}` : '/api/plugin';
    let dispatched = false, reply;
    try {
      await ready(); // SAME authenticated client; never health-check AFTER a reply.
      httpStatus = undefined;
      await emit({ operation: 'request-intent', httpMethod: kind === 'rpc' ? 'POST' : 'GET', path, directory, input });
      dispatched = true;
      try {
        const value = await bounded(options => kind === 'rpc'
          ? client.rpc.call({ rpcID: 'boy-scout-wishes', method, location: { directory }, input }, options)
          : client.plugin.list({ location: { directory } }, options), requestMs);
        reply = { exit: 0, status: httpStatus, value };
      } catch (error) {
        // SDK2.2.7 declared() preserves the actual JSON _tag/type/data directly.
        // No guessed HttpError unwrap; auth/protocol/transport are never validation.
        if (kind !== 'rpc' || httpStatus !== 400 || error?._tag !== 'RpcError'
          || typeof error.type !== 'string' || typeof error.message !== 'string') throw error;
        reply = { exit: 1, status: httpStatus, value: { _tag: error._tag, type: error.type, message: error.message,
          ...(Object.hasOwn(error, 'data') ? { data: error.data } : {}) } };
      }
      await emit({ operation: 'definitive-reply', path, directory, input, ...reply });
      return reply; // No service/readback operation may discard this response.
    } catch (error) {
      stopped = true;
      const safe = reply ? new DefinitiveReplyEvidenceError(redact(reply), redact(identity))
        : ownFaults.has(error) ? error : fault(errorKind(error));
      try { await emit({ operation: 'request-stopped', path, directory, dispatched, status: httpStatus, error: safe.message }); }
      catch { safe.secondaryEvidenceFailed = true; }
      if (reply || safe.secondaryEvidenceFailed) evidenceFallback(safe);
      throw safe;
    } finally { busy = false; }
  }
  return { connect, rpc: (directory, method, input) => request('rpc', directory, method, input),
    catalog: directory => request('catalog', directory), get identity() { return identity; },
    get securityContext() { return connectionPolicy?.securityContext; },
    // SDK discovery cannot constrain URL/PID/security context BEFORE its own probe.
    originBeforeDiscovery: 'Unsupported' };
}
