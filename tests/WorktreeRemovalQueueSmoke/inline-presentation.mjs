import assert from 'node:assert/strict';

// Same decision UI is used in the row popover and the server queue dialog.
export async function inlinePresentation(question) {
  const result = await question.evaluate(element => {
    const actions = element.querySelector('.decision-actions'), retry = actions.querySelector('.decision-retry');
    const secondary = [...actions.querySelectorAll('button:not(.decision-retry):not(.danger)')];
    const rect = node => { const { left, top, right, bottom, width } = node.getBoundingClientRect(); return { left, top, right, bottom, width }; };
    const error = element.querySelector('.decision-error'), reason = error?.querySelector('p');
    return { actions: rect(actions), retry: rect(retry), retryBackground: getComputedStyle(retry).backgroundColor,
      secondaryBackground: getComputedStyle(secondary[0]).backgroundColor,
      dangerBackground: actions.querySelector('.danger') ? getComputedStyle(actions.querySelector('.danger')).backgroundColor : null,
      secondary: secondary.map(rect), rootSize: parseFloat(getComputedStyle(document.documentElement).fontSize),
      error: error ? { background: getComputedStyle(error).backgroundColor, cardBackground: getComputedStyle(element).backgroundColor,
        border: getComputedStyle(error).borderTopWidth, fontSize: parseFloat(getComputedStyle(reason).fontSize),
        icon: error.querySelector('[aria-hidden="true"]')?.textContent,
        overflow: error.scrollWidth > error.clientWidth + 2, text: reason.textContent } : null,
      dangerPromoted: !!actions.querySelector('.danger.primary, .danger.decision-retry') };
  });
  assert(Math.abs(result.retry.width - result.actions.width) < 2, 'Retry must span the action area');
  assert.notEqual(result.retryBackground, result.secondaryBackground, 'Retry must have the primary accent');
  assert.equal(result.secondary.length, 2);
  assert(result.secondary.every(button => button.top >= result.retry.bottom + 6), 'Secondary choices must be below retry');
  assert(Math.abs(result.secondary[0].top - result.secondary[1].top) < 2, 'Secondary choices must share their own row');
  assert(!result.dangerPromoted, 'Loss consent must not acquire the safe primary style');
  if (result.dangerBackground) assert.notEqual(result.dangerBackground, result.retryBackground);
  if (result.error) {
    assert.notEqual(result.error.background, result.error.cardBackground, 'Concrete failure needs a distinct neutral area');
    assert(parseFloat(result.error.border) >= 1 && result.error.fontSize >= result.rootSize && !result.error.overflow, JSON.stringify(result.error));
    assert.equal(result.error.icon, 'folder_open');
  }
  return result;
}
