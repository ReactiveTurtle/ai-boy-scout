import { TaskDiffFileViewModel } from './task-diff-file.view-model';

export interface TaskDiffTreeNode {
  key: string;
  path: string;
  label: string;
  count: number;
  children: TaskDiffTreeNode[];
  file: TaskDiffFileViewModel | null;
}

export function taskDiffTree(files: readonly TaskDiffFileViewModel[]): TaskDiffTreeNode[] {
  const root: TaskDiffTreeNode = { key: 'root', path: '', label: '', count: 0, children: [], file: null };
  const directories = new Map<string, TaskDiffTreeNode>([['', root]]);
  for (const file of files) {
    let parent = root, path = '';
    for (const segment of file.directory.split('/').filter(Boolean)) {
      path = path ? `${path}/${segment}` : segment;
      let directory = directories.get(path);
      if (!directory) { directory = { key: 'folder:' + path, path, label: segment, count: 0, children: [], file: null }; directories.set(path, directory); parent.children.push(directory); }
      directory.count++; parent = directory;
    }
    parent.children.push({ key: file.id, path: file.path, label: file.name, count: 1, children: [], file });
  }
  const compact = (node: TaskDiffTreeNode): TaskDiffTreeNode => {
    let current = node, label = node.label;
    while (!current.file && current.children.length === 1 && !current.children[0].file) {
      current = current.children[0]; label += ' / ' + current.label;
    }
    return { ...current, label, children: current.children.map(compact).sort((a, b) => Number(!!a.file) - Number(!!b.file) || a.label.localeCompare(b.label, 'ru', { numeric: true })) };
  };
  return root.children.map(compact).sort((a, b) => Number(!!a.file) - Number(!!b.file) || a.label.localeCompare(b.label, 'ru', { numeric: true }));
}
