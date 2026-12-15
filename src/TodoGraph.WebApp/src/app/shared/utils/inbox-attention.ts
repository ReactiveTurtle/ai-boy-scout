import { OpenCodeInboxItemModel } from '../models/todo-graph.models';

export function requiresInboxAttention(item: OpenCodeInboxItemModel): boolean {
  if (item.kind === 'Notification') return !item.notification?.readAt;
  return item.kind !== 'ProcessState' || !['Completed', 'Stopped'].includes(item.processStatus ?? '');
}
