// Read-only, SHA-verified volume audit. Outputs counts/hashes, never source text or prompts.
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');

(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [snapshotDirectory, output] = process.argv.slice(2);
  if (!snapshotDirectory || !output) throw new Error('audit-volume.cjs <existing snapshot directory> <output-directory>');
  const manifest = JSON.parse(await fs.readFile(path.join(snapshotDirectory, 'manifest.json'), 'utf8'));
  const entry = manifest.files.find(file => file.path === 'todograph.json');
  const bytes = await fs.readFile(path.join(snapshotDirectory, entry.path));
  const hash = crypto.createHash('sha256').update(bytes).digest('hex').toUpperCase();
  if (bytes.length !== entry.bytes || hash !== entry.sha256) throw new Error('Pinned source SHA mismatch.');
  const text = bytes.toString('utf8'), root = JSON.parse(text), strings = new Map(), fields = new Map();
  function scan(value, field = '', pointer = '') {
    if (typeof value === 'string') {
      if (value.length < 256) return;
      const key = crypto.createHash('sha256').update(value).digest('hex');
      if (!strings.has(key)) strings.set(key, { characters: value.length, encoded: JSON.stringify(value).length, count: 0, pointer });
      strings.get(key).count++;
      if (!fields.has(field)) fields.set(field, { occurrences: 0, characters: 0, distinct: new Set() });
      const group = fields.get(field); group.occurrences++; group.characters += value.length; group.distinct.add(key);
    } else if (Array.isArray(value)) value.forEach((item, index) => scan(item, field, pointer + '/' + index));
    else if (value && typeof value === 'object') for (const [key, item] of Object.entries(value)) scan(item, key, pointer + '/' + key);
  }
  scan(root);
  const repeated = [...strings.entries()].filter(([, value]) => value.count > 1).map(([sha256, value]) => ({ sha256, ...value,
    repeatedCharacters: value.characters * (value.count - 1), encodedSavings: (value.encoded - 96) * (value.count - 1) }));
  const sections = Object.entries(root).map(([name, value]) => ({ name, entries: Array.isArray(value) ? value.length : null,
    characters: JSON.stringify(value).length })).sort((a, b) => b.characters - a.characters);
  const dictionary = new Map(); let decodedJsonStrings = 0;
  function normalize(value, depth = 0) {
    if (typeof value === 'string' && value.length >= 256) {
      if (depth < 8 && /^[\s]*[\[{]/.test(value)) {
        try {
          const parsed = JSON.parse(value);
          if (parsed && typeof parsed === 'object') { decodedJsonStrings++; return { $encodedJson: normalize(parsed, depth + 1) }; }
        } catch { /* Original non-JSON string remains unique content. */ }
      }
      const key = crypto.createHash('sha256').update(value).digest('hex');
      if (!dictionary.has(key)) dictionary.set(key, value);
      return { $text: key };
    }
    if (Array.isArray(value)) return value.map(item => normalize(item, depth));
    if (value && typeof value === 'object') return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, normalize(item, depth)]));
    return value;
  }
  const normalized = normalize(root);
  const normalizedCharacters = JSON.stringify({ document: normalized, texts: Object.fromEntries(dictionary) }).length;
  const result = { snapshotId: manifest.id, sourceSha256: hash, originalCharacters: text.length,
    exactLongStringDedupSavings: repeated.reduce((sum, value) => sum + value.encodedSavings, 0), sections,
    expandedJsonAndExactTextDictionary: { characters: normalizedCharacters, decodedJsonStrings, uniqueTexts: dictionary.size,
      reductionFactor: text.length / normalizedCharacters, limitation: 'Volume experiment only. Production requires typed references, original pointers, and a versioned checkpoint representation.' },
    stringFields: [...fields.entries()].map(([name, value]) => ({ name, occurrences: value.occurrences, distinct: value.distinct.size, characters: value.characters }))
      .sort((a, b) => b.characters - a.characters), largestRepeats: repeated.sort((a, b) => b.repeatedCharacters - a.repeatedCharacters).slice(0, 15),
    modelCalls: 0, sourceWrites: 0, limitation: 'Exact strings >=256 characters in todograph.json only; not a semantic quality assessment.' };
  await fs.mkdir(output, { recursive: true }); await fs.writeFile(path.join(output, 'audit-result.json'), JSON.stringify(result, null, 2));
  console.log(JSON.stringify(result, null, 2));
})().catch(error => { console.error(error); process.exitCode = 1; });
