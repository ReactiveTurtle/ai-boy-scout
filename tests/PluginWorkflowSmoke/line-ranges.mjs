import assert from 'node:assert/strict';

export async function checkSelectedRange(widget, side, start, end) {
  const result = await widget.evaluate(node => {
    const root = node.shadowRoot, targets = [...root.querySelectorAll('.comment-target')], composer = root.querySelector('.line-composer');
    return { line: node.draft?.line, text: node.draft?.text, highlighted: targets.length,
      pressed: root.querySelectorAll('.line-comment-trigger[aria-pressed=true]').length,
      adjacent: composer?.previousElementSibling === targets.at(-1), heading: root.querySelector('.composer-heading')?.textContent,
      quote: root.querySelector('.composer pre')?.textContent };
  });
  assert(result.line, 'A completed enabled gutter gesture must open its range draft: ' + JSON.stringify(result));
  assert.equal(result.line.side, side); assert.equal(result.line.number, start); assert.equal(result.line.endNumber, end);
  assert.equal(result.highlighted, end - start + 1); assert.equal(result.pressed, end - start + 1); assert(result.adjacent);
  assert(result.heading.includes(`строкам ${start}–${end}`)); assert.equal(result.quote, result.line.text);
  assert.equal(result.quote.split('\n').length, end - start + 1);
  return result;
}

export async function selectRangeByShift(widget, side, start, end) {
  const button = number => widget.locator(`.line-comment-trigger[data-side="${side}"][data-number="${number}"]`);
  await button(start).click(); await button(end).click({ modifiers: ['Shift'] });
  return checkSelectedRange(widget, side, Math.min(start, end), Math.max(start, end));
}

export async function selectRangeByDrag(page, widget, side, start, end) {
  const from = widget.locator(`.line-comment-trigger[data-side="${side}"][data-number="${start}"]`), to = widget.locator(`.line-comment-trigger[data-side="${side}"][data-number="${end}"]`);
  await page.waitForFunction(({ side, start, end }) => {
    const root = document.querySelector('tg-git-changes')?.shadowRoot;
    return [start, end].every(number => { const button = root?.querySelector(`.line-comment-trigger[data-side="${side}"][data-number="${number}"]`); return button && !button.disabled; });
  }, { side, start, end });
  await from.scrollIntoViewIfNeeded(); await to.scrollIntoViewIfNeeded();
  const a = await from.boundingBox(), b = await to.boundingBox();
  await page.mouse.move(a.x + a.width / 2, a.y + a.height / 2); await page.mouse.down();
  await page.mouse.move(b.x + b.width / 2, b.y + b.height / 2, { steps: 10 }); await page.mouse.up();
  return checkSelectedRange(widget, side, Math.min(start, end), Math.max(start, end));
}
