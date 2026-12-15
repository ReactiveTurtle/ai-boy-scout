export type TaskPanel = 'progress' | 'task' | 'diff' | 'artifacts' | 'timeline' | 'analysis' | 'application';

export const taskPanels: readonly TaskPanel[] = ['progress', 'task', 'diff', 'artifacts', 'timeline', 'analysis', 'application'];

export interface ProjectNavigationContext {
  projectName: string | null;
  taskTitle?: string | null;
  extensionTitle?: string | null;
}
