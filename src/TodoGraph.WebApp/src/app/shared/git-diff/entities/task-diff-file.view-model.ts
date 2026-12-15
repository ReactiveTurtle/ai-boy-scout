import { TaskDiffFileModel } from './task-diff.model';

export interface TaskDiffFileViewModel extends TaskDiffFileModel {
  name: string;
  directory: string;
  anchor: string;
  statusLabel: string;
  sourceLabel: string | null;
  statusIcon: string;
  typeIcon: string;
  typeClass: string;
  statusClass: string;
  accessibleLabel: string;
}

const statuses: Record<TaskDiffFileModel['status'], { label: string; icon: string }> = {
  Added: { label: 'Добавлен', icon: 'add_circle' }, Modified: { label: 'Изменён', icon: 'edit' },
  Deleted: { label: 'Удалён', icon: 'remove_circle' }, Renamed: { label: 'Переименован', icon: 'drive_file_rename_outline' },
  Copied: { label: 'Скопирован', icon: 'file_copy' }, TypeChanged: { label: 'Изменён тип', icon: 'sync' },
  Conflicted: { label: 'Конфликт', icon: 'warning' },
};

export function taskDiffFileViewModel(file: TaskDiffFileModel, index: number): TaskDiffFileViewModel {
  const slash = file.path.lastIndexOf('/');
  const name = file.path.slice(slash + 1);
  const extension = name.split('.').at(-1)?.toLowerCase() ?? '';
  const type = ['png', 'jpg', 'jpeg', 'gif', 'svg', 'webp', 'ico'].includes(extension) ? { icon: 'image', group: 'image' }
    : file.kind === 'Binary' ? { icon: 'draft', group: 'binary' }
    : ['cs', 'ts', 'tsx', 'js', 'jsx', 'html', 'scss', 'css', 'vue', 'razor', 'py', 'sql', 'sh', 'ps1'].includes(extension) ? { icon: 'code', group: 'code' }
    : ['json', 'xml', 'resx', 'yaml', 'yml', 'toml', 'config', 'csproj', 'props'].includes(extension) ? { icon: 'data_object', group: 'config' }
    : { icon: 'description', group: 'document' };
  const status = statuses[file.status];
  const sourceLabel = file.source === 'Untracked' ? 'Не в индексе' : null;
  return { ...file, name, directory: slash < 0 ? '' : file.path.slice(0, slash), anchor: `task-diff-file-${index}`,
    statusLabel: status.label, sourceLabel, statusIcon: file.kind === 'Unavailable' ? 'warning' : status.icon,
    typeIcon: type.icon, typeClass: type.group, statusClass: file.kind === 'Unavailable' ? 'limited' : file.status.toLowerCase(),
    accessibleLabel: [file.path, status.label, sourceLabel, file.kind === 'Unavailable' ? 'Содержимое недоступно' : null].filter(Boolean).join(' · ') };
}
