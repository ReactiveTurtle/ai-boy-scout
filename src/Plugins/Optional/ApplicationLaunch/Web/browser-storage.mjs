// Package-local notification for the existing durable browser records, not another registry.
const eventName = 'todograph:application-launch-storage';
export function launchStorageChannel(key, onChange) {
  const origin = crypto.randomUUID();
  const changed = event => {
    const data = event.type === 'storage' ? { key: event.key, value: event.newValue } : event.detail ?? {};
    if (data.key && data.key === key() && data.origin !== origin) onChange(data.value);
  };
  return {
    connect() { window.addEventListener(eventName, changed); window.addEventListener('storage', changed); },
    disconnect() { window.removeEventListener(eventName, changed); window.removeEventListener('storage', changed); },
    write(value) {
      const currentKey = key(); localStorage.setItem(currentKey, value);
      window.dispatchEvent(new CustomEvent(eventName, { detail: { key: currentKey, value, origin } }));
    },
  };
}
