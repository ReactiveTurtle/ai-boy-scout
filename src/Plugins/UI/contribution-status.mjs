/** Presentation model only. Reading/mounting remains owned by each controller. */
export function contributionProblems(sources) {
  const problems = new Map();
  const add = (key, problem, source) => {
    let group = problems.get(key);
    if (!group) { group = { key, ...problem, sources: [], diagnostics: new Set(), updatedAt: null, retained: false }; problems.set(key, group); }
    if (!group.sources.includes(source)) group.sources.push(source);
    group.retained ||= source.records.some(record => record.elementNode);
    group.diagnostics.add(problem.error);
    // The oldest successful observation is the conservative time for a grouped source.
    if (problem.updatedAt && (!group.updatedAt || problem.updatedAt < group.updatedAt)) group.updatedAt = problem.updatedAt;
  };
  for (const source of sources) {
    const { discovery, records } = source;
    if (discovery.error) add(discovery.errorKind === 'context' ? 'context' : 'catalog', {
      heading: discovery.errorKind === 'context' ? 'Не удалось подключить действия для выбранного контекста' : 'Не удалось обновить каталог плагинов',
      message: discovery.errorKind === 'context' ? 'Проверьте выбранный проект и рабочую копию. Подключение будет проверено заново.' :
        'Доступность действий плагинов не подтверждена. Попробуйте загрузить каталог ещё раз.',
      error: discovery.error, updatedAt: discovery.updatedAt,
    }, source);
    // A scope failure already explains its dependent records; do not repeat it per plugin.
    if (discovery.errorKind === 'context' && discovery.error) continue;
    for (const record of records.filter(record => record.error)) add(`plugin:${record.pluginId}`, {
      pluginId: record.pluginId, heading: `Не удалось загрузить действия плагина «${record.pluginName || record.pluginId}»`,
      message: record.state === 'unavailable' ? 'Плагин отключён или недоступен для этого проекта. Проверьте его подключение в настройках проекта.' :
        'Попробуйте загрузить действия ещё раз. Повтор касается только загрузки интерфейса.',
      error: record.error, updatedAt: record.updatedAt,
    }, source);
  }
  return [...problems.values()].map(problem => ({ ...problem,
    message: problem.message + (problem.retained ? ' Уже загруженное содержимое сохранено.' : '') }));
}
