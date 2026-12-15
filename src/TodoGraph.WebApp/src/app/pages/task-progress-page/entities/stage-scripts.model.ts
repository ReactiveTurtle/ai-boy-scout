import { StageScriptPlan } from '../../../shared/models/stage-automation.models';
export interface StageScriptsModel { plans: StageScriptPlan[]; loading: boolean; error: string | null; }
