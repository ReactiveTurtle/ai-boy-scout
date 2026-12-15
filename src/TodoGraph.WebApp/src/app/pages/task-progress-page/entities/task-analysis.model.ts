import { TaskAnalysisModel, TaskAnalysisDetailModel } from '../../../shared/models/task-analysis.models';

export interface TaskAnalysisPanelModel {
  items: TaskAnalysisModel[];
  cursor: number | null;
  detail: TaskAnalysisDetailModel | null;
}

export const emptyTaskAnalysisPanel = (): TaskAnalysisPanelModel => ({ items: [], cursor: null, detail: null });
