export interface TaskSupplementModel {
  id: number;
  requestId: string;
  text: string;
  source?: 'Unknown' | 'TaskChat' | 'Agent' | 'PluginAction';
  createdAt: string;
  status: 'Pending' | 'Reviewing' | 'Applying' | 'Applied' | 'Recorded' | 'Failed';
  reason: string | null;
  assignment: string | null;
  error: string | null;
  chatId: string | null;
  blocksExecution: boolean;
  images?: { id: string; fileName: string }[];
}

export interface TaskSupplementPageModel {
  items: TaskSupplementModel[];
  nextCursor: number | null;
}
