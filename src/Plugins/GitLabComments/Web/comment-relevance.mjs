const labels = { Relevant: 'Актуально', NotRelevant: 'Неактуально', PartiallyRelevant: 'Частично', Uncertain: 'Неясно' };

// One source-owned meaning for both the discussion and the public remark status.
export function commentRelevance(item, discussion, historical = false) {
  const latest = item.reviews?.filter(job => job.discussionId === discussion.id).at(-1);
  let state = 'NotAssessed', label = 'Не оценено', reason = 'Актуальность замечания ещё не оценена ИИ. Запустите разбор.';
  if (latest && ['Queued', 'Running'].includes(latest.status)) {
    state = 'Assessing'; label = 'Оцениваем'; reason = 'ИИ оценивает актуальность замечания в отдельном разборе.';
  } else if (Object.hasOwn(labels, latest?.recommendation?.relevance)) {
    const stale = historical || !latest.isCurrent || latest.codeContext?.isCurrent !== true || latest.markApplication === 'Stale' ||
      item.codeRefresh?.[discussion.id]?.state === 'Error';
    state = stale ? 'Stale' : latest.recommendation.relevance;
    label = stale ? 'Перепроверить' : labels[state];
    reason = stale ? 'Контекст оценки изменился или не подтверждён. Предыдущий вывод сохранён в разборе; запустите новый.' : latest.recommendation.reason;
  } else if (['Failed', 'Unknown', 'Blocked'].includes(latest?.status)) {
    state = 'Uncertain'; label = 'Неясно'; reason = 'Оценка не завершена или её исход не подтверждён. Подробности — в разборе.';
  }
  const tone = state === 'Relevant' ? 'success' : state === 'Stale' ? 'error' : ['Assessing', 'PartiallyRelevant', 'Uncertain'].includes(state) ? 'pending' : 'neutral';
  return { state, label, reason, tone };
}
