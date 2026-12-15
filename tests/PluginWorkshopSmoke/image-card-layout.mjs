import assert from 'node:assert/strict';

export async function inspectImageCards(widget) {
  const cards = await widget.locator('app-reply-image-attachments figure').evaluateAll(nodes => nodes.map(node => {
    const preview = node.querySelector('.image-open'), caption = node.querySelector('figcaption'), remove = node.querySelector('.remove-image');
    const imageBox = preview.getBoundingClientRect(), captionBox = caption.getBoundingClientRect(), removeBox = remove.getBoundingClientRect();
    const name = node.querySelector('.file-name'), size = node.querySelector('.file-size');
    return { name: name.textContent, size: size.textContent, bytes: Number(size.dataset.bytes), exact: size.title,
      display: getComputedStyle(node).display, nameFont: getComputedStyle(name).fontSize, sizeFont: getComputedStyle(size).fontSize,
      horizontal: imageBox.right <= captionBox.left && captionBox.right <= removeBox.left,
      nameClipped: name.scrollHeight > name.clientHeight + 1 || name.scrollWidth > name.clientWidth + 1,
      actionCount: node.querySelectorAll('button').length, removeLabel: remove.textContent.trim(),
      removeClipped: remove.scrollWidth > remove.clientWidth + 1,
    };
  }));
  assert(cards.length > 0);
  for (const card of cards) {
    assert.equal(card.display, 'grid'); assert(card.horizontal, card.name);
    assert.equal(card.nameClipped, false, card.name); assert.equal(card.removeClipped, false);
    assert.equal(card.nameFont, '16px'); assert.equal(card.sizeFont, '14px');
    assert.equal(card.actionCount, 2, 'Only open preview and one explicit remove per image');
    assert.equal(card.removeLabel, 'Удалить'); assert(card.bytes > 0);
    assert.equal(Number(card.exact.replace(/\D/g, '')), card.bytes, 'Exact bytes remain available beside rounded size');
  }
  return cards;
}

export async function addLongImageCards(widget, page) {
  const png = Buffer.from(await page.evaluate(() => {
    const canvas = document.createElement('canvas'); canvas.width = canvas.height = 2;
    canvas.getContext('2d').fillRect(0, 0, 2, 2);
    return canvas.toDataURL('image/png').split(',')[1];
  }), 'base64');
  const longName = 'Очень-длинное-русское-название-скриншота-для-проверки-переноса-'.repeat(3) + '.png';
  const first = Buffer.alloc(1536), second = Buffer.alloc(2048); png.copy(first); png.copy(second);
  await widget.locator('app-reply-image-attachments input[type=file]').setInputFiles([
    { name: longName, mimeType: 'image/png', buffer: first }, { name: 'второе-вложение.png', mimeType: 'image/png', buffer: second },
  ]);
  await widget.getByRole('button', { name: 'Удалить изображение ' + longName, exact: true }).waitFor();
  await page.waitForFunction(() => !document.querySelector('[aria-label="Сохранение и восстановление изображений"]'));
  const cards = await inspectImageCards(widget);
  assert(cards.some(card => card.bytes === 1536 && card.size === '1,5 КиБ' && card.name.includes(longName)));
  assert(cards.some(card => card.bytes === 2048 && card.size === '2 КиБ'));
  return longName;
}

export async function removeLongImageCards(widget, page, longName) {
  const remove = widget.getByRole('button', { name: 'Удалить изображение ' + longName, exact: true });
  await remove.focus(); await remove.press('Enter');
  await remove.waitFor({ state: 'detached' });
  await page.waitForFunction(() => !document.querySelector('[aria-label="Сохранение и восстановление изображений"]'));
  const second = widget.getByRole('button', { name: 'Удалить изображение второе-вложение.png', exact: true });
  await second.click(); await second.waitFor({ state: 'detached' });
  await page.waitForFunction(() => !document.querySelector('[aria-label="Сохранение и восстановление изображений"]'));
  assert.equal(await widget.locator('app-reply-image-attachments figure').count(), 1, 'Only selected cards were removed');
  assert.equal(await widget.locator('app-reply-image-attachments .file-name').textContent(), '1. image.png');
}
