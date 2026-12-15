import { ProcessModel, ProcessRunModel } from '../../../shared/models/todo-graph.models';
export interface ReviewRule { id: string; instruction: string; sourcePath: string; sourceQuote: string; verificationKind: 'Source' | 'Behavior' | 'Execution'; }
export interface RuleSource { path: string; content: string; sha256: string; }
export interface RuleSet { id: string; version: number; rules: ReviewRule[]; sources: RuleSource[]; emptySetApproved: boolean; }
export interface ReviewPolicy { revision: number; enabled: boolean; ruleSetId: string; processId: string; entryStageId: string; model: string; variant: string | null; inputPaths: string[]; protectedStageIds: string[]; explicitBoundary: boolean; }
export type ReviewPolicyRequest = Omit<ReviewPolicy, 'revision' | 'protectedStageIds' | 'explicitBoundary'> & { expectedRevision: number; protectedStageIds: string[] | null };
export interface ProjectReview { ruleSet: RuleSet | null; policy: ReviewPolicy | null; }
export interface ReviewEvidence { path: string; offset: number; length: number; }
export interface ReviewFinding { id: string; description: string; location: ReviewEvidence; }
export interface RuleReport { ruleId: string; attemptId: string; outcome: 'NoViolation' | 'Violation' | 'NotApplicable' | 'Blocked'; summary: string; evidence: ReviewEvidence[]; findings: ReviewFinding[]; }
export type DecisionKind = 'NotApplicableConfirmed' | 'FindingRejected' | 'RiskAccepted' | 'FixVerified';
export interface RuleDecision { ruleId: string; findingId: string | null; kind: DecisionKind; reason: string; }
export interface ReviewGeneration { id: string; ruleSetId: string; number: number; revision: number; fingerprint: string; reports: RuleReport[]; decisions: RuleDecision[];
  decisionHistory: { at: string; verificationGenerationId: string | null; decision: RuleDecision }[];
  attempts: { id: string; ruleId: string; number: number; phase: string; error: string | null; chatUrl: string | null }[]; }
export interface TaskReview { required: boolean; revision: number; ruleSetId: string | null; error: string | null; currentGenerationId: string | null;
  gate: { allowed: boolean; allowedWithExceptions: boolean; blockers: { code: string; ruleId: string | null; message: string }[] } | null;
  generations: ReviewGeneration[]; runId: string | null; stageExecutionId: string | null; reworkRoutes: { id: string; label: string }[]; inputPaths: string[]; model: string | null; variant: string | null; entryStageId: string | null; protectedStageIds: string[]; explicitBoundary: boolean; }
export interface RuleReviewModel { project: ProjectReview | null; task: TaskReview | null; processes: ProcessModel[]; run: ProcessRunModel | null; loading: boolean; error: string | null; }
export interface ReviewFixRequest { expectedRunId: string; expectedExecutionId: string; generationId: string; expectedGenerationRevision: number; ruleId: string; findingId: string; transitionId: string; comment: string; }
