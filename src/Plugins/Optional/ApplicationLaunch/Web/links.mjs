// Package-local informational launch output. Never permission, readiness proof or navigation by itself.
export const linksPrefix = 'TG_APPLICATION_LINKS=';
export function readLaunchLinks(service) {
  if (!service?.processIds?.length || service.error || service.state !== 'Running') return [];
  let latest = null;
  for (const line of service.output ?? []) {
    if (typeof line !== 'string' || line.length > 4096 || !line.startsWith(linksPrefix)) continue;
    try {
      const value = JSON.parse(line.slice(linksPrefix.length));
      if (value?.version !== 1 || typeof value.at !== 'string' || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$/.test(value.at) || !Number.isFinite(Date.parse(value.at)) ||
          !Array.isArray(value.links) || value.links.length > 4) continue;
      const links = [], urls = new Set();
      for (const item of value.links) {
        if (!item || typeof item.label !== 'string' || !item.label.trim() || item.label.length > 80 || /[\u0000-\u001f\u007f]/.test(item.label) ||
            typeof item.url !== 'string' || item.url.length > 1024 || /[\s\u0000-\u001f\u007f\\]/.test(item.url)) throw new Error('Invalid launch link');
        const url = new URL(item.url);
        // Local loopback and explicit single-label aliases; never embed one project's host/path rules here.
        const localHost = ['127.0.0.1', '[::1]'].includes(url.hostname) || /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(url.hostname);
        if (!['http:', 'https:'].includes(url.protocol) || !localHost || url.username || url.password || url.search || url.hash || url.port && Number(url.port) < 1 || urls.has(url.href)) throw new Error('Unsafe launch link');
        urls.add(url.href); links.push({ label: item.label, url: url.href });
      }
      if (!latest || Date.parse(value.at) >= Date.parse(latest.at)) latest = { at: value.at, links };
    } catch { /* Other output or invalid declarations never turn into links. */ }
  }
  return latest?.links ?? [];
}
