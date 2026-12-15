export interface OrderedPluginContribution { order: number; pluginId: string; slot: string; element: string; }

/** Priority only; the stable technical identity breaks ties using ordinal, not locale ordering. */
export function comparePluginContributions(left: OrderedPluginContribution, right: OrderedPluginContribution): number {
  const priority = left.order - right.order;
  if (priority) return priority;
  for (const field of ['pluginId', 'slot', 'element'] as const) {
    if (left[field] !== right[field]) return left[field] < right[field] ? -1 : 1;
  }
  return 0;
}
