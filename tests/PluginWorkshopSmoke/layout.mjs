import assert from 'node:assert/strict';
import { join } from 'node:path';
import { writeFile } from 'node:fs/promises';

// Shared by the owned HTTP fixture and the GET-only installed scenario.
// Only browser-local drafts/window geometry change; never submits a user message.
export async function verifyWorkshopLayout(page, context, output, checks) {
  const widget = page.locator('app-workshop-page');
  const textbox = widget.getByRole('textbox', { name: 'Сообщение мастерской', exact: true });
  const originalDraft = await textbox.inputValue();
  const originalFont = await page.evaluate(() => document.documentElement.style.fontSize);
  const draft = 'Черновик проверки компоновки — не отправлять.\nДлинная русская строка сохраняется при изменении размера окна и увеличении шрифта.';
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  async function capture(label, fixed = false, font = 16) {
    const geometry = await widget.evaluate(node => {
      const panel = node.querySelector('.chat-panel').getBoundingClientRect();
      const composer = node.querySelector('.composer').getBoundingClientRect();
      const reading = node.querySelector('.chat-body').getBoundingClientRect();
      const rect = box => ({ top: box.top, bottom: box.bottom, height: box.height });
      return { width: innerWidth, height: innerHeight, panel: rect(panel), composer: rect(composer), reading: rect(reading),
        overflow: document.documentElement.scrollWidth > innerWidth + 1,
        fields: [...node.querySelectorAll('textarea,select')].filter(item => item.getClientRects().length).map(item => getComputedStyle(item).fontSize),
        clipped: [...node.querySelectorAll('button')].filter(item => item.getClientRects().length && (item.scrollWidth > item.clientWidth + 3 || item.scrollHeight > item.clientHeight + 3)).map(item => item.textContent),
         hiddenProfile: [...node.querySelectorAll('.model-toolbar select')].some(item => item.closest('details:not([open])')),
         profileAboveTranscript: node.querySelector('.model-toolbar').getBoundingClientRect().bottom <= node.querySelector('.chat-body').getBoundingClientRect().top + 2 };
    });
    await writeFile(join(output, label + '-geometry.json'), JSON.stringify(geometry, null, 2));
    await page.screenshot({ path: join(output, label + '.png'), fullPage: false });
    assert.equal(geometry.overflow, false, label); assert.deepEqual(geometry.clipped, [], label);
    assert(geometry.fields.every(size => size === font + 'px'), label + ': semantic form size');
     assert.equal(geometry.hiddenProfile, false, label + ': profiles remain discoverable');
     assert.equal(geometry.profileAboveTranscript, true, label + ': model/mode are above the conversation');
    assert(geometry.reading.bottom <= geometry.composer.top + 2, label + ': composer never overlaps the reading area');
    assert(geometry.composer.bottom <= geometry.panel.bottom + 2, label + ': composer stays inside its panel');
    if (fixed) {
      assert(geometry.composer.bottom <= geometry.height - 4, label + ': desktop composer must fit the actual window');
      assert(geometry.reading.height >= 100, label + ': usable reading height');
    }
    checks.push({ label, ...geometry });
  }
  async function reachable(label) {
    for (const control of [textbox, widget.getByRole('combobox', { name: 'Модель мастерской', exact: true }), widget.getByRole('button', { name: 'Отправить', exact: true })]) {
      await control.scrollIntoViewIfNeeded();
      const box = await control.boundingBox();
      const height = await page.evaluate(() => innerHeight);
      assert(box && box.y >= -1 && box.y + box.height <= height + 1, label + ': control is reachable by scrolling');
    }
    assert.equal(await textbox.inputValue(), draft, label + ': draft retained');
  }
  try {
    await textbox.fill(draft);
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.evaluate(() => document.querySelector('.page-host').scrollTo(0, 0));
    await capture('layout-desktop', true);
    await textbox.focus();
    const model = widget.getByRole('combobox', { name: 'Модель мастерской', exact: true });
    if (await model.isEnabled()) {
     await model.focus();
      assert(await model.evaluate(node => node === document.activeElement), 'Keyboard reaches the visible model picker');
    } else assert(await textbox.evaluate(node => node === document.activeElement), 'Running-workflow draft remains keyboard accessible');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
    await page.waitForFunction(() => innerWidth < 650);
    await reachable('narrow'); await capture('layout-narrow-composer');
    await page.evaluate(() => document.querySelector('.page-host').scrollTo(0, 0));
    await capture('layout-narrow-heading');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 1280, height: 620 } });
    await page.waitForFunction(() => innerHeight < 720 && innerWidth > 1050);
    await reachable('short'); await capture('layout-short-composer');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.evaluate(() => { document.documentElement.style.fontSize = '125%'; document.querySelector('.page-host').scrollTo(0, 0); });
    await reachable('large-text'); await capture('layout-large-text', false, 20);
    await page.evaluate(font => { document.documentElement.style.fontSize = font; document.querySelector('.page-host').scrollTo(0, 0); }, originalFont);
    await textbox.fill(originalDraft);
    await page.evaluate(() => document.querySelector('.page-host').scrollTo(0, 0));
    await capture('layout-final-desktop', true);
  } finally {
    await page.evaluate(font => { document.documentElement.style.fontSize = font; }, originalFont);
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    if (await textbox.count()) await textbox.fill(originalDraft);
  }
}
