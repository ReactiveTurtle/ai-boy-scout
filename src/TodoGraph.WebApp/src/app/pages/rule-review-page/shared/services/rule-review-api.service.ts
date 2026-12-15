import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { RuleReviewApiInterface } from './rule-review-api.service.interface';
import { ProjectReview, ReviewEvidence, ReviewFixRequest, ReviewPolicyRequest, ReviewRule, RuleDecision, RuleSet, RuleSource, TaskReview } from '../../entities/rule-review.model';
@Injectable()
export class RuleReviewApiService implements RuleReviewApiInterface {
  private readonly http = inject(HttpClient);
  private root(project: string): string { return `/api/projects/${project}/rule-review`; }
  private taskRoot(project: string, task: string): string { return `/api/projects/${project}/tasks/${task}/rule-review`; }
  project(project: string): Promise<ProjectReview> { return firstValueFrom(this.http.get<ProjectReview>(this.root(project))); }
  sources(project: string, paths: string[], taskId: string | null): Promise<RuleSource[]> { return firstValueFrom(this.http.post<RuleSource[]>(`${this.root(project)}/sources`, { paths, taskId })); }
  approve(project: string, expectedVersion: number, rules: ReviewRule[], sources: RuleSource[], emptySetApproved: boolean, taskId: string | null): Promise<RuleSet> {
    return firstValueFrom(this.http.post<RuleSet>(`${this.root(project)}/rule-sets`, { expectedVersion, rules, sources: sources.map(({ path, sha256 }) => ({ path, sha256 })), emptySetApproved, taskId }));
  }
  policy(project: string, value: ReviewPolicyRequest): Promise<void> { return firstValueFrom(this.http.put<void>(`${this.root(project)}/policy`, value)); }
  task(project: string, task: string): Promise<TaskReview> { return firstValueFrom(this.http.get<TaskReview>(this.taskRoot(project, task))); }
  refresh(project: string, task: string): Promise<{ ready: boolean }> { return firstValueFrom(this.http.post<{ ready: boolean }>(`${this.taskRoot(project, task)}/refresh`, {})); }
  decide(project: string, task: string, generation: string, expectedRevision: number, decision: RuleDecision): Promise<void> { return firstValueFrom(this.http.post<void>(`${this.taskRoot(project, task)}/generations/${generation}/decisions`, { expectedRevision, decision })); }
  retry(project: string, task: string, generation: string, expectedRevision: number, ruleId: string): Promise<void> { return firstValueFrom(this.http.post<void>(`${this.taskRoot(project, task)}/generations/${generation}/retry`, { expectedRevision, ruleId })); }
  adopt(project: string, task: string, expectedRevision: number, ruleSetId: string, entryStageId: string, inputPaths: string[], model: string, variant: string | null, protectedStageIds: string[] | null): Promise<void> { return firstValueFrom(this.http.post<void>(`${this.taskRoot(project, task)}/adopt`, { expectedRevision, ruleSetId, entryStageId, inputPaths, model, variant, protectedStageIds })); }
  material(project: string, task: string, generation: string, evidence: ReviewEvidence): Promise<{ text: string; path: string; sha256: string }> {
    const params = new HttpParams().set('path', evidence.path).set('offset', evidence.offset).set('length', Math.min(evidence.length, 16384));
    return firstValueFrom(this.http.get<{ text: string; path: string; sha256: string }>(`${this.taskRoot(project, task)}/generations/${generation}/material`, { params }));
  }
  requestFix(project: string, task: string, request: ReviewFixRequest): Promise<void> { return firstValueFrom(this.http.post<void>(`${this.taskRoot(project, task)}/request-fix`, request)); }
  reconcile(project: string, task: string, attemptId: string, chatId: string, expectedRevision: number): Promise<void> { return firstValueFrom(this.http.post<void>(`${this.taskRoot(project, task)}/reconcile`, { attemptId, chatId, expectedRevision })); }
}
