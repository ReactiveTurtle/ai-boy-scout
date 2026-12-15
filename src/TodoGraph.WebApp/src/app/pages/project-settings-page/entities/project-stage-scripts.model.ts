import { StageAutomationDefinition } from '../../../shared/models/stage-automation.models';
import { ProcessModel } from '../../../shared/models/todo-graph.models';

export interface ProjectStageScriptsModel {
  revision: number; draft: StageAutomationDefinition; processes: ProcessModel[];
  loading: boolean; saving: boolean; dirty: boolean; error: string | null; notice: string | null; expandedScriptId: string | null;
}
