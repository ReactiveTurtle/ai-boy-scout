const assert = require('node:assert/strict');

module.exports.assertIndependentRoutes = async page => {
  assert.equal(await page.locator('.edge-halo').count(), 0, 'no background path erases neighboring connections');
  const outline = await page.locator('.graph-edge').first().evaluate(edge => getComputedStyle(edge).outlineStyle);
  assert.equal(outline, 'none', 'SVG focus does not draw an unrelated black bounding rectangle');
  const data = await page.locator('.graph-edge').evaluateAll(edges => edges.map((edge, index) => {
    const path = edge.querySelector('.edge-line');
    let current = null; const segments = [];
    for (const match of path.getAttribute('d').matchAll(/([MLQ])([^MLQ]*)/g)) {
      const values = (match[2].match(/[-+]?(?:\d*\.)?\d+(?:e[-+]?\d+)?/gi) || []).map(Number);
      if (match[1] === 'M') current = { x: values[0], y: values[1] };
      else if (match[1] === 'L') { const next = { x: values[0], y: values[1] }; if (current) segments.push({ a: current, b: next }); current = next; }
      else current = { x: values[2], y: values[3] };
    }
    return { index, name: edge.querySelector('title').textContent, segments };
  }));
  const overlaps = [];
  for (let one = 0; one < data.length; one++) for (let two = one + 1; two < data.length; two++) {
    for (const a of data[one].segments) for (const b of data[two].segments) {
      let shared = 0;
      if (Math.abs(a.a.y - a.b.y) < .01 && Math.abs(b.a.y - b.b.y) < .01 && Math.abs(a.a.y - b.a.y) < .01)
        shared = Math.min(Math.max(a.a.x, a.b.x), Math.max(b.a.x, b.b.x)) - Math.max(Math.min(a.a.x, a.b.x), Math.min(b.a.x, b.b.x));
      if (Math.abs(a.a.x - a.b.x) < .01 && Math.abs(b.a.x - b.b.x) < .01 && Math.abs(a.a.x - b.a.x) < .01)
        shared = Math.min(Math.max(a.a.y, a.b.y), Math.max(b.a.y, b.b.y)) - Math.max(Math.min(a.a.y, a.b.y), Math.min(b.a.y, b.b.y));
      if (shared > 24) overlaps.push(`${data[one].name} / ${data[two].name}: ${shared.toFixed(1)} shared units`);
    }
  }
  assert.deepEqual(overlaps, [], 'independent connections do not share a long rendered segment');
  const styles = await page.locator('.edge-line').first().evaluate(line => ({ width: parseFloat(getComputedStyle(line).strokeWidth), vector: getComputedStyle(line).vectorEffect }));
  assert.ok(styles.width >= 2);
  assert.equal(styles.vector, 'non-scaling-stroke');
  const labelErrors = await page.locator('.graph-edge').evaluateAll(edges => {
    const errors = [];
    const labels = [];
    const nodes = [...document.querySelectorAll('.graph-node')].map(node => ({ x: Number(node.dataset.worldX), y: Number(node.dataset.worldY), width: 238, height: 144 }));
    const overlaps = (a, b) => a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y;
    for (const edge of edges) {
      const text = edge.querySelector('.edge-label text'); const box = edge.querySelector('.label-box').getBBox();
      const bounds = text.getBBox(); const original = edge.querySelector('title').textContent;
      if (text.textContent !== original) errors.push(`Abbreviated transition: ${original}`);
      if (bounds.x < box.x - 1 || bounds.y < box.y - 1 || bounds.x + bounds.width > box.x + box.width + 1 || bounds.y + bounds.height > box.y + box.height + 1)
        errors.push(`Text exceeds full box: ${original}`);
      if (nodes.some(node => overlaps(box, node)) || labels.some(label => overlaps(box, label))) errors.push(`Label overlaps a node/label: ${original}`);
      labels.push(box);
    }
    return errors;
  });
  assert.deepEqual(labelErrors, [], 'complete measured labels do not cover nodes or one another');
};
