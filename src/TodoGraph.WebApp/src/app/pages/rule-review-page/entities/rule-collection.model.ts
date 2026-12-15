import { ReviewRule, RuleSource } from './rule-review.model';
export interface RuleCollectionRequest { requestId: string; processId: string; expectedRevision: number; sources: { path: string; sha256: string }[]; model: string; variant: string | null; }
export interface RuleCollectionSummary { id: string; processId: string; status: string; revision: number; createdAt: string; error: string | null; }
export interface CollectedRule { id: string; instruction: string; verificationKind: ReviewRule['verificationKind']; scopePath: string;
  citations: { path: string; offset: number; length: number; quote: string }[]; stages: { stageId: string; reason: string }[]; unassignedReason: string | null; }
export interface RuleCollectionView { collection: RuleCollectionSummary; processRevision: number; model: string; variant: string | null; fingerprint: string;
  sources: { path: string; scopePath: string; sha256: string; characters: number }[]; stages: { id: string; title: string }[];
  draft: { collectionId: string; rules: CollectedRule[]; sources: { path: string; status: string; summary: string }[];
    issues: { kind: string; ruleIds: string[]; description: string }[] } | null;
  freshness: string; freshnessReason: string | null; chatUrl: string | null; }
export interface RuleCollectionModel { history: RuleCollectionSummary[]; selectedId: string | null; detail: RuleCollectionView | null; sources: RuleSource[]; error: string | null; }
export interface CollectedRuleDecision { ruleId: string; accepted: boolean; reason: string; stages: { stageId: string; reason: string }[]; }
export interface CollectedIssueDecision { issueIndex: number; resolution: string; reason: string; }
export interface RuleCollectionApproval { requestId: string; expectedCollectionRevision: number; expectedBindingRevision: number;
  rules: CollectedRuleDecision[]; issues: CollectedIssueDecision[]; emptySetApproved: boolean; }
export interface ProjectStageRuleVersionSummary { id: string; collectionId: string; number: number; createdAt: string; }
export interface ProjectStageRuleVersion { version: ProjectStageRuleVersionSummary; processId: string; processRevision: number;
  inputFingerprint: string; approval: RuleCollectionApproval; rules: CollectedRule[];
  ownStageRules: { stageId: string; title: string; rules: { id: string; instruction: string }[] }[]; freshness: string; freshnessReason: string | null; }
export interface ProjectStageRuleBinding { revision: number; current: ProjectStageRuleVersion | null; history: ProjectStageRuleVersionSummary[]; }
export interface RuleApprovalEditor { key: string; bindingRevision: number;
  rules: { ruleId: string; choice: string; reason: string; stages: { stageId: string; title: string; selected: boolean; reason: string }[] }[];
  issues: { issueIndex: number; resolution: string; reason: string }[]; emptySetApproved: boolean; }
