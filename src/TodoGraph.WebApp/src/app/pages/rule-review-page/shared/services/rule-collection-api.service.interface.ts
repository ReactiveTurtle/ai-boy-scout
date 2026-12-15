import { InjectionToken } from '@angular/core';
import { RuleCollectionRequest, RuleCollectionSummary, RuleCollectionView, RuleCollectionApproval, ProjectStageRuleBinding, ProjectStageRuleVersion } from '../../entities/rule-collection.model';
export interface RuleCollectionApiInterface {
  request(projectId: string, request: RuleCollectionRequest): Promise<RuleCollectionSummary>;
  list(projectId: string): Promise<RuleCollectionSummary[]>;
  get(projectId: string, id: string): Promise<RuleCollectionView>;
  cancel(projectId: string, id: string, expectedRevision: number): Promise<void>;
  reconcile(projectId: string, id: string, expectedRevision: number, chatId: string): Promise<void>;
  approve(projectId: string, id: string, approval: RuleCollectionApproval): Promise<ProjectStageRuleVersion>;
  binding(projectId: string, processId: string): Promise<ProjectStageRuleBinding>;
  version(projectId: string, versionId: string): Promise<ProjectStageRuleVersion>;
}
export const RULE_COLLECTION_API = new InjectionToken<RuleCollectionApiInterface>('RULE_COLLECTION_API');
