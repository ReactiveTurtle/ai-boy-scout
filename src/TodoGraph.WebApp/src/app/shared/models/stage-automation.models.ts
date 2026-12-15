export interface StageScript { id: string; title: string; command: string; timeoutSeconds: number; }
export interface StageScriptBinding { scriptId: string; processId: string; stageId: string; phase: 'Before' | 'After'; }
export interface StageAutomationDefinition { scripts: StageScript[]; bindings: StageScriptBinding[]; }
export interface StageAutomationView { revision: number; definition: StageAutomationDefinition; }
export interface StageScriptAttempt {
  id: string; scriptId: string; title: string; phase: 'Before' | 'After'; state: string;
  exitCode: number | null; output: string; error: string | null; startedAt: string | null; completedAt: string | null;
}
export interface StageScriptPlan {
  executionId: string; runId: string; configurationRevision: number; directory: string; createdAt: string;
  historical: boolean; attempts: StageScriptAttempt[];
}
