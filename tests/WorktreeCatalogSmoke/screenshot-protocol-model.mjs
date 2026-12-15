/** Parse actual Playwright debug labels, retaining protocol metadata only. */
export function protocolMetadata(line, phase, at = new Date().toISOString()) {
  const plain = line.replace(/\u001b\[[0-9;]*m/g, '');
  const match = plain.match(/pw:protocol\s+(SEND ►|◀ RECV)\s+(\{.*\})/);
  if (!match) return null;
  let data; try { data = JSON.parse(match[2]); } catch { return null; }
  return { direction: match[1] === 'SEND ►' ? 'send' : 'receive', id: data.id, sessionId: data.sessionId,
    method: data.method, errorCode: data.error?.code, phase, at };
}
