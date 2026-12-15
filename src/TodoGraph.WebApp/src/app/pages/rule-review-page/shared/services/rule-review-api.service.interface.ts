import { InjectionToken } from '@angular/core';
import { ProjectReview, ReviewEvidence, ReviewFixRequest, ReviewPolicyRequest, ReviewRule, RuleDecision, RuleSet, RuleSource, TaskReview } from '../../entities/rule-review.model';
export interface RuleReviewApiInterface {
  project(project: string): Promise<ProjectReview>;
  sources(project: string, paths: string[], taskId: string | null): Promise<RuleSource[]>;
  approve(project: string, expectedVersion: number, rules: ReviewRule[], sources: RuleSource[], emptySetApproved: boolean, taskId: string | null): Promise<RuleSet>;
  policy(project: string, value: ReviewPolicyRequest): Promise<void>;
  task(project: string, task: string): Promise<TaskReview>;
  refresh(project: string, task: string): Promise<{ ready: boolean }>;
  decide(project: string, task: string, generation: string, revision: number, decision: RuleDecision): Promise<void>;
  retry(project: string, task: string, generation: string, revision: number, ruleId: string): Promise<void>;
  adopt(project: string, task: string, revision: number, ruleSetId: string, entryStageId: string, inputPaths: string[], model: string, variant: string | null, protectedStageIds: string[] | null): Promise<void>;
  material(project: string, task: string, generation: string, evidence: ReviewEvidence): Promise<{ text: string; path: string; sha256: string }>;
  requestFix(project: string, task: string, request: ReviewFixRequest): Promise<void>;
  reconcile(project: string, task: string, attemptId: string, chatId: string, expectedRevision: number): Promise<void>;
}
export const RULE_REVIEW_API = new InjectionToken<RuleReviewApiInterface>('RULE_REVIEW_API');
