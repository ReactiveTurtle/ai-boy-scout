const channelName = 'todograph:tasks:jira-tags:v1';
const changed = 'invalidate';
const local = new EventTarget();
let receiver, watchers = 0;

export function watchJiraTags(invalidate) {
  local.addEventListener(changed, invalidate);
  if (++watchers === 1) {
    try {
      receiver = new BroadcastChannel(channelName);
      receiver.onmessage = event => { if (event.data === changed) local.dispatchEvent(new Event(changed)); };
    } catch { /* Local notification and bounded freshness still apply. */ }
  }
  return () => {
    local.removeEventListener(changed, invalidate);
    if (--watchers === 0) { receiver?.close(); receiver = undefined; }
  };
}

// Deliberately global: Jira account/monitor are shared and a link may move projects.
// No metadata crosses the channel. The guarded owner GET re-reads current state.
export function invalidateJiraTags() {
  local.dispatchEvent(new Event(changed));
  let sender;
  try {
    // BroadcastChannel does not echo to the sending object; local delivery already happened.
    if (receiver) receiver.postMessage(changed);
    else { sender = new BroadcastChannel(channelName); sender.postMessage(changed); }
  }
  catch { /* Browsers without BroadcastChannel still update the same document. */ }
  finally { sender?.close(); }
}
