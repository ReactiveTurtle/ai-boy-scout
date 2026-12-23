// Only completed, user-visible assistant text in the bounded window counts.
// Tool/reasoning activity and read/session timestamps are not chat answers.
export function lastAnswerTime(messages, now) {
  if (!Array.isArray(messages) || messages.length > 10) throw new Error('Неверное окно ответов. Повторите чтение.');
  for (const message of messages) {
    if (message.type !== 'assistant' || !message.content?.some(part => part.type === 'text' && part.text?.trim())) continue;
    const time = message.time?.completed;
    // A newer incomplete/invalid text answer must not be replaced by an older one.
    return Number.isSafeInteger(time) && time > 0 && time <= now ? new Date(time).toISOString() : null;
  }
  return null;
}

export function compareAnswers(left, right, answers, now) {
  const time = task => {
    const entry = answers[task.id];
    if (!entry || entry.sessionID !== task.session || entry.error) return null;
    const age = now - Date.parse(entry.value?.observedAt);
    if (!Number.isFinite(age) || age < 0 || age > 30000) return null;
    const value = Date.parse(entry.value?.lastAnswerAt);
    return Number.isFinite(value) ? value : null;
  };
  const a = time(left), b = time(right);
  return (a == null ? b == null ? 0 : 1 : b == null ? -1 : a - b) || right.id - left.id;
}
