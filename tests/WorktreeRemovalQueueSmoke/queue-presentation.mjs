import assert from 'node:assert/strict';

// Shared by the native archive, retention and installed read-only UI scenarios.
export async function queuePresentation(card) {
  const result = await card.evaluate(element => {
    const style = getComputedStyle(element), rootSize = parseFloat(getComputedStyle(document.documentElement).fontSize);
    const archives = [...element.querySelectorAll('.archive-result')].map(archive => {
      const cleanup = archive.querySelector('.archive-cleanup'), summary = archive.querySelector('summary');
      const deadline = cleanup?.querySelector('time'), heading = cleanup?.querySelector('strong');
      const warning = /Неполный \/ неподтверждённый архив|Проблем:/.test(summary.textContent);
      const badge = archive.querySelector('.archive-problems');
      return { grouped: cleanup?.getAttribute('aria-label') === 'Автоочистка ZIP',
        deadline: deadline?.getAttribute('datetime'), headingSize: heading && parseFloat(getComputedStyle(heading).fontSize),
        summarySize: parseFloat(getComputedStyle(summary).fontSize),
        overflow: cleanup && cleanup.scrollWidth > cleanup.clientWidth + 2,
        background: cleanup && getComputedStyle(cleanup).backgroundColor,
        warning, warningStyled: summary.parentElement.classList.contains('archive-warning'),
        summaryColor: getComputedStyle(summary).color,
        badgeColor: badge && getComputedStyle(badge).color,
        badgeFragments: badge?.getClientRects().length,
        badgeBackground: badge && getComputedStyle(badge).backgroundColor };
    });
    return { rootSize, border: style.borderTopWidth, radius: style.borderTopLeftRadius,
      background: style.backgroundColor, padding: style.paddingLeft, archives };
  });
  assert(parseFloat(result.border) >= 1 && parseFloat(result.radius) > 0 && parseFloat(result.padding) >= 12, JSON.stringify(result));
  for (const archive of result.archives) {
    assert(archive.grouped && Number.isFinite(Date.parse(archive.deadline)), JSON.stringify(archive));
    assert(archive.headingSize >= result.rootSize && archive.summarySize >= result.rootSize * .875 && !archive.overflow, JSON.stringify(archive));
    assert.notEqual(archive.background, result.background, 'Retention area must be visually distinct from the operation');
    if (archive.warning) {
      assert(archive.warningStyled, 'Incomplete archive/problems must retain a warning, not a success appearance');
      assert.equal(archive.summaryColor, 'rgb(123, 84, 25)');
      if (archive.badgeColor) { assert.equal(archive.badgeColor, archive.summaryColor); assert.equal(archive.badgeBackground, 'rgb(255, 245, 222)'); assert.equal(archive.badgeFragments, 1, 'Short problem count must stay together'); }
    }
  }
  return result;
}
