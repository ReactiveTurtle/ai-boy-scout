import assert from 'node:assert/strict';

export async function checkChatPresentation(root, scale = 1) {
  const chats = await root.evaluate(root => {
    const hosts = root.matches('app-comment-discussion') ? [root] : [...root.querySelectorAll('app-comment-discussion')];
    return hosts.filter(host => host.getClientRects().length).map(host => {
      const transcript = host.querySelector('.chat-transcript'), bounds = host.querySelector('.chat-messages')?.getBoundingClientRect();
      const left = bounds?.left ?? 0, right = bounds?.right ?? 0;
      const composer = host.querySelector('.chat-composer'), textarea = composer?.querySelector('textarea'), send = composer?.querySelector('.reply-action');
      const decisions = host.querySelector('.proposal-actions');
      return {
        messages: [...host.querySelectorAll('[data-author]')].map(message => {
          const rect = message.getBoundingClientRect();
          return { author: message.dataset.author, leftInset: rect.left - left, rightInset: right - rect.right,
            icon: message.querySelector('header app-icon')?.textContent.trim() };
        }),
        composer: !!textarea && !!send && getComputedStyle(composer).display === 'grid',
        inputSize: textarea ? parseFloat(getComputedStyle(textarea).fontSize) : null,
        rows: textarea?.rows,
        decisions: !!decisions && !composer?.contains(decisions) && ['.accept', '.reject'].every(selector => decisions.querySelector(selector)?.getClientRects().length),
        compactTranscript: !!transcript && transcript.clientHeight <= Math.min(22 * parseFloat(getComputedStyle(document.documentElement).fontSize), innerHeight * .45) + 2 && getComputedStyle(transcript).overflowY === 'auto' && transcript.scrollWidth <= transcript.clientWidth + 1,
        composerOutsideTranscript: !!transcript && !transcript.contains(composer) && !transcript.contains(decisions),
      };
    });
  });
  assert(chats.length > 0, 'The check must inspect a rendered real chat');
  for (const chat of chats) {
    assert(chat.composer && chat.decisions, 'Sending belongs to the compact composer; explicit accept/reject remain visible outside it');
    assert(chat.compactTranscript && chat.composerOutsideTranscript, 'Only the short message window scrolls; composer and decisions remain outside it');
    assert.equal(chat.inputSize, 16 * scale); assert.equal(chat.rows, 2);
    for (const message of chat.messages) {
      assert.equal(message.icon, { human: 'person', coordinator: 'forum', executor: 'build' }[message.author], 'Every author has its distinct role pictogram as well as a text label');
      if (message.author === 'human') assert(message.leftInset >= 10 && Math.abs(message.rightInset) <= 2, 'Human messages align right without reducing their text');
      else assert(Math.abs(message.leftInset) <= 2 && message.rightInset >= 10, 'Coordinator and executor messages align left');
    }
  }
  return chats;
}
