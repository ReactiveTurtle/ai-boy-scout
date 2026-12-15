export const initialRead = () => ({ value: null, reading: false, error: '', updatedAt: null });
export const statusLabel = plugin => plugin.enabled ? 'Включён для проекта' : !plugin.available ? 'Не загружен' :
  !plugin.configuredEnabled ? 'Отключён для проекта' : 'Зависимость недоступна';
export function projectPlugins(value, projectId) {
  if (value?.projectId !== projectId || !Array.isArray(value.plugins) || value.plugins.length > 4096 ||
      new Set(value.plugins.map(plugin => plugin.id)).size !== value.plugins.length || value.plugins.some(plugin =>
        !/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(plugin.id) || !['name', 'version'].every(key => typeof plugin[key] === 'string') ||
        !['enabled', 'configuredEnabled', 'available'].every(key => typeof plugin[key] === 'boolean') ||
        plugin.reason != null && typeof plugin.reason !== 'string')) throw new Error('Состояние плагинов проекта не подтверждено.');
  return value.plugins;
}
export function visiblePlugins(plugins, query, filter) {
  const search = query.trim().toLocaleLowerCase('ru');
  return (plugins ?? []).filter(plugin => (filter === 'all' || plugin.enabled === (filter === 'enabled')) &&
    (!search || [plugin.name, plugin.id, plugin.version].some(value => value.toLocaleLowerCase('ru').includes(search))));
}
export function pluginCounts(plugins) {
  if (plugins === null) return null;
  const enabled = plugins.filter(plugin => plugin.enabled).length;
  return { all: plugins.length, enabled, inactive: plugins.length - enabled };
}
