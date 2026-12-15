import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import styles from './jira-worktree-tags.scss';
import { watchJiraTags } from './jira-tag-invalidation.mjs';

const snapshots = new Map(), pendingProjects = new Set();
const MAX_SCOPES = 8, MAX_READS = 2, SNAPSHOT_TTL = 180_000, MIN_INTERVAL = 2_000;
const projectPattern = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;
const issueKey = /^[A-Z][A-Z0-9_]{0,62}-[0-9]{1,18}$/;
const now = () => performance.now();
const validBranch = branch => branch === null || typeof branch === 'string';

function directoryKey(directory, windows) {
  if (typeof directory !== 'string' || directory.length > 4096 || /[\x00-\x1f\x7f]/.test(directory)) return null;
  const path = windows ? directory.replace(/\\/g, '/') : directory;
  if (!(windows ? /^(?:[a-z]:\/|\/\/[^/?.][^/]*\/[^/]+)/i : /^\//).test(path) || /(?:^|\/)\.{1,2}(?:\/|$)/.test(path)) return null;
  const trimmed = path.replace(/\/+$/, '');
  // Avoid JS Unicode case expansions equating different Windows names (e.g. ß and SS).
  return windows ? trimmed.replace(/[A-Z]/g, c => c.toLowerCase()) : trimmed || '/';
}

function indexSnapshot(data, project) {
  if (data?.projectId !== project || typeof data.windowsPaths !== 'boolean' || !Array.isArray(data.links) || data.links.length > 2000) throw new Error('Invalid Jira snapshot');
  const links = new Map();
  for (const link of data.links) {
    const dir = directoryKey(link?.directory, data.windowsPaths);
    if (!dir || !validBranch(link.branch) || typeof link.key !== 'string' || !issueKey.test(link.key) || typeof link.url !== 'string' ||
        link.url.length > 2200 || /[\s\\]/.test(link.url) || !/^https:\/\/[^/@]+\//i.test(link.url)) continue;
    let url;
    try { url = new URL(link.url); } catch { continue; }
    if (url.protocol !== 'https:' || url.username || url.password || url.search || url.hash || !url.pathname.endsWith(`/browse/${link.key}`)) continue;
    if (!links.has(dir)) links.set(dir, new Map());
    const branches = links.get(dir);
    if (!branches.has(link.branch)) branches.set(link.branch, new Map());
    branches.get(link.branch).set(link.key, url.href);
  }
  return { windows: data.windowsPaths, links };
}

function notify(entry) { for (const row of entry.rows) row.requestUpdate(); }

// Drain demanded scopes in queue order. No row performs its own fetch or owns a retry timer.
function drain() {
  if (document.visibilityState !== 'visible') return;
  for (const entry of [...snapshots.values()]) {
    if (pendingProjects.size >= MAX_READS) break;
    if (!entry.wanted || !entry.rows.size || pendingProjects.has(entry.project) || entry.delay) continue;
    const delay = entry.next - now();
    if (delay > 0) { entry.delay = setTimeout(() => { entry.delay = null; drain(); }, delay); continue; }
    // A scope that receives another observation during its read goes behind the waiting scopes.
    snapshots.delete(entry.scope);
    snapshots.set(entry.scope, entry);
    void read(entry);
  }
}

async function read(entry) {
  const abort = entry.abort = new AbortController();
  pendingProjects.add(entry.project);
  entry.next = now() + MIN_INTERVAL;
  entry.wanted = false;
  clearTimeout(entry.expire);
  entry.snapshot = null;
  notify(entry);
  try {
    const signal = AbortSignal.any([abort.signal, AbortSignal.timeout(8_000)]);
    const response = await fetch(`/api/plugins/tasks/projects/${entry.project}/jira/worktree-tags`, {
      signal,
      credentials: 'same-origin', cache: 'no-store', redirect: 'error', headers: { Accept: 'application/json' }
    });
    if (!response.ok || !response.headers.get('Content-Type')?.includes('application/json')) return;
    const snapshot = indexSnapshot(await response.json(), entry.project);
    if (snapshots.get(entry.scope) !== entry || !entry.rows.size || signal.aborted || entry.wanted) return;
    entry.snapshot = snapshot;
    entry.validUntil = now() + SNAPSHOT_TTL;
    // Revalidate the local owner snapshot once per expiry, only on a visible active scope.
    // A failed read leaves no snapshot and arms no timer.
    entry.expire = setTimeout(() => {
      if (entry.rows.size && document.visibilityState === 'visible') invalidate(entry);
      else { entry.snapshot = null; notify(entry); }
    }, SNAPSHOT_TTL);
  } catch { /* An optional tag never turns a failed request into row UI. */ }
  finally {
    entry.abort = null;
    pendingProjects.delete(entry.project);
    notify(entry);
    drain();
  }
}

function invalidate(entry) {
  entry.snapshot = null;
  clearTimeout(entry.expire);
  entry.wanted = true;
  notify(entry);
  drain();
}

function release(row) {
  const entry = row.entry;
  row.entry = null;
  if (!entry || !entry.rows.delete(row) || entry.rows.size) return;
  // Coalesce a list rerender; evict, cancel timers and abort if the last row really went away.
  entry.idle = setTimeout(() => {
    snapshots.delete(entry.scope);
    clearTimeout(entry.delay);
    clearTimeout(entry.expire);
    entry.abort?.abort();
    entry.events.abort();
    entry.unwatch();
    drain();
  }, 300);
}

class JiraWorktreeTags extends LitElement {
  static properties = { context: { attribute: false } };
  static styles = css`${unsafeCSS(styles)}`;

  connectedCallback() { super.connectedCallback(); this.requestUpdate(); }
  disconnectedCallback() { super.disconnectedCallback(); release(this); }

  address() {
    const { projectId, epoch, repositoryPath, directory, active, tree } = this.context ?? {};
    if (typeof projectId !== 'string' || !projectPattern.test(projectId) || !directory || tree?.exists !== true || tree.path !== directory || !validBranch(tree.branch) || active === false) return null;
    const project = projectId.toLowerCase();
    return { project, scope: JSON.stringify([project, epoch ?? 0, repositoryPath ?? '']), directory, branch: tree.branch };
  }

  willUpdate() {
    const address = this.isConnected ? this.address() : null;
    if (!address || this.entry?.scope !== address.scope) release(this);
    if (address) this.attach(address);
    const entry = this.entry;
    const snapshot = entry?.validUntil > now() ? entry.snapshot : null;
    this.links = snapshot
      ? snapshot.links.get(directoryKey(address.directory, snapshot.windows))?.get(address.branch) : null;
    this.hidden = !this.links?.size;
  }

  attach({ project, scope }) {
    const joining = !this.entry;
    if (joining) {
      let entry = snapshots.get(scope);
      if (!entry) {
        if (snapshots.size >= MAX_SCOPES) return;
        entry = { project, scope, rows: new Set(), observed: -Infinity, next: 0, events: new AbortController() };
        snapshots.set(scope, entry);
        // Clear even an idle retained snapshot and fence its pending read. Drain still requires rows.
        entry.unwatch = watchJiraTags(() => invalidate(entry));
        const foreground = () => {
          if (!entry.rows.size || entry.abort || document.visibilityState !== 'visible') return;
          if (entry.wanted) drain();
          else if (!entry.snapshot || now() >= entry.next) invalidate(entry);
        };
        for (const event of ['focus', 'online']) window.addEventListener(event, foreground, { signal: entry.events.signal });
        document.addEventListener('visibilitychange', foreground, { signal: entry.events.signal });
      }
      clearTimeout(entry.idle);
      entry.rows.add(this);
      this.entry = entry;
    }
    const entry = this.entry;
    // A newer catalog observation can invalidate, but it does not age the saved link.
    const observed = Date.parse(this.context.worktreeObservedAt);
    if (observed > entry.observed) { entry.observed = observed; invalidate(entry); }
    else if (joining && !entry.abort && (!entry.snapshot || now() >= entry.validUntil)) invalidate(entry);
    else if (joining && entry.wanted) drain();
  }

  render() {
    return this.links?.size ? Array.from(this.links, ([key, url]) => html`<a href=${url} target="_blank" rel="noopener noreferrer">Jira · ${key}</a>`) : nothing;
  }
}

if (!customElements.get('tg-jira-worktree-tags')) customElements.define('tg-jira-worktree-tags', JiraWorktreeTags);
