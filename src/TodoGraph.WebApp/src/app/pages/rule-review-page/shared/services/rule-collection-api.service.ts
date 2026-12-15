import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { RuleCollectionApiInterface } from './rule-collection-api.service.interface';
import { RuleCollectionRequest, RuleCollectionSummary, RuleCollectionView, RuleCollectionApproval, ProjectStageRuleBinding, ProjectStageRuleVersion } from '../../entities/rule-collection.model';
@Injectable()
export class RuleCollectionApiService implements RuleCollectionApiInterface {
  private readonly http = inject(HttpClient);
  private root(projectId: string): string { return `/api/projects/${projectId}/rule-collections`; }
  request(projectId: string, request: RuleCollectionRequest): Promise<RuleCollectionSummary> { return firstValueFrom(this.http.post<RuleCollectionSummary>(this.root(projectId), request)); }
  list(projectId: string): Promise<RuleCollectionSummary[]> { return firstValueFrom(this.http.get<RuleCollectionSummary[]>(this.root(projectId))); }
  get(projectId: string, id: string): Promise<RuleCollectionView> { return firstValueFrom(this.http.get<RuleCollectionView>(`${this.root(projectId)}/${id}`)); }
  cancel(projectId: string, id: string, expectedRevision: number): Promise<void> { return firstValueFrom(this.http.post<void>(`${this.root(projectId)}/${id}/cancel`, { expectedRevision })); }
  reconcile(projectId: string, id: string, expectedRevision: number, chatId: string): Promise<void> { return firstValueFrom(this.http.post<void>(`${this.root(projectId)}/${id}/reconcile`, { expectedRevision, chatId })); }
  approve(projectId: string, id: string, approval: RuleCollectionApproval): Promise<ProjectStageRuleVersion> { return firstValueFrom(this.http.post<ProjectStageRuleVersion>(`${this.root(projectId)}/${id}/approve`, approval)); }
  binding(projectId: string, processId: string): Promise<ProjectStageRuleBinding> { return firstValueFrom(this.http.get<ProjectStageRuleBinding>(`${this.root(projectId)}/bindings/${processId}`)); }
  version(projectId: string, versionId: string): Promise<ProjectStageRuleVersion> { return firstValueFrom(this.http.get<ProjectStageRuleVersion>(`${this.root(projectId)}/versions/${versionId}`)); }
}
