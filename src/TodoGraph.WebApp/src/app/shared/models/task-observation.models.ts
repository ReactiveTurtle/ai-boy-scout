export interface TaskObservationModel {
  id: number;
  title: string;
  stageTitle: string;
  observedAt: string;
  completedAt: string | null;
  status: 'Pending' | 'Reviewing' | 'Published' | 'Failed';
  reply: string | null;
  error: string | null;
  canRetry: boolean;
}

export interface TaskObservationPageModel {
  items: TaskObservationModel[];
  nextCursor: number | null;
}
