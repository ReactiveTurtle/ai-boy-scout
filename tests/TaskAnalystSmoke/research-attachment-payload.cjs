// Offline SHA-verified binary attachment audit. Never decodes images for viewing, sends a model request or edits evidence.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [source, output] = process.argv.slice(2); assert.ok(source && output);
  const hash = data => crypto.createHash('sha256').update(data).digest('hex').toUpperCase();
  const manifestBytes = await fs.readFile(path.join(source, 'manifest.json')), manifest = JSON.parse(manifestBytes);
  assert.equal(manifest.id, '176e5046-ed7a-49a6-876c-8bb2e486b9ff');
  const images = [], unknown = [], seen = new Map(); let verifiedFiles = 0;
  function walk(node, pointer, file) {
    if (!node || typeof node !== 'object') return;
    if (!Array.isArray(node) && typeof node.data === 'string' && /\/files\/\d+$/.test(pointer)) {
      const raw = node.data, uri = /^data:([^;,]+);base64,([A-Za-z0-9+/=\r\n]+)$/.exec(raw), base64 = uri ? uri[2] : raw;
      const mime = node.mime ?? node.contentType ?? node.mediaType ?? uri?.[1] ?? null;
      if (base64.length >= 512 && /^[A-Za-z0-9+/=\r\n]+$/.test(base64)) {
        const decoded = Buffer.from(base64, 'base64'), canonical = base64.replace(/[\r\n]/g, '');
        const roundtrip = decoded.toString('base64') === canonical;
        const signature = decoded.subarray(0, 8).toString('hex').toUpperCase();
        const format = signature === '89504E470D0A1A0A' ? 'png' : signature.startsWith('FFD8FF') ? 'jpeg' :
          decoded.subarray(0, 6).toString('ascii').match(/^GIF8[79]a$/) ? 'gif' :
            decoded.subarray(0, 4).toString('ascii') === 'RIFF' && decoded.subarray(8, 12).toString('ascii') === 'WEBP' ? 'webp' : null;
        const item = { path: file.path, sourceSha256: file.sha256, pointer: pointer + '/data', declaredMime: mime,
          rawCharacters: raw.length, decodedBytes: decoded.length, sha256: hash(decoded), exactBase64Roundtrip: roundtrip,
          format, dataUri: !!uri, width: format === 'png' ? decoded.readUInt32BE(16) : null, height: format === 'png' ? decoded.readUInt32BE(20) : null };
        if (roundtrip && format) { images.push(item); seen.set(item.sha256, (seen.get(item.sha256) ?? 0) + 1); }
        else unknown.push(item);
      }
    }
    if (Array.isArray(node)) node.forEach((child, i) => walk(child, pointer + '/' + i, file));
    else for (const [key, child] of Object.entries(node)) if (child && typeof child === 'object') walk(child, pointer + '/' + key.replaceAll('~', '~0').replaceAll('/', '~1'), file);
  }
  for (const file of manifest.files.filter(f => f.path.endsWith('/transcript.json'))) {
    const target = path.resolve(source, file.path); assert.ok(target.startsWith(path.resolve(source) + path.sep));
    const bytes = await fs.readFile(target); assert.equal(hash(bytes), file.sha256); assert.equal(bytes.length, file.bytes);
    walk(JSON.parse(bytes.toString('utf8')), '', file); verifiedFiles++;
  }
  const unique = [...new Map(images.map(x => [x.sha256, x])).values()];
  const result = { status: 'PASS', snapshot: manifest.id, manifestSha256: hash(manifestBytes), verifiedFiles,
    imageOccurrences: images.length, distinctImages: unique.length, rawAttachmentCharacters: images.reduce((s, x) => s + x.rawCharacters, 0),
    distinctBase64Characters: unique.reduce((s, x) => s + x.rawCharacters, 0), imageFormats: [...new Set(images.map(x => x.format))],
    bareBase64Occurrences: images.filter(x => !x.dataUri).length,
    repeatedImages: [...seen].sort((a, b) => b[1] - a[1]).slice(0, 12).map(([sha256, occurrences]) => ({ sha256, occurrences })),
    examples: unique.slice(0, 5), unknownCount: unknown.length,
    modelCalls: 0, sourceWrites: 0, visualAssessment: false,
    limitation: 'Only original transcript files[].data with exact Base64 roundtrip and PNG/JPEG/GIF/WebP signature; a proposed manifest must retain every occurrence, metadata, raw archive and explicit no-visual-evidence boundary. This is no new production representation.' };
  await fs.mkdir(output, { recursive: true }); await fs.writeFile(path.join(output, 'attachment-payload-result.json'), JSON.stringify(result, null, 2), { flag: 'wx' });
  console.log(JSON.stringify(result));
})().catch(e => { console.error(e); process.exitCode = 1; });
