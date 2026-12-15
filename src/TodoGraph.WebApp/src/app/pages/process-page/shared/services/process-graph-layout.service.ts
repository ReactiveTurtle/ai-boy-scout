import { Injectable } from '@angular/core';
import { GraphPositions } from '../../entities/process-graph.view-model';
import { ProcessGraphLayoutServiceInterface } from './process-graph-layout.service.interface';

@Injectable()
export class ProcessGraphLayoutService implements ProcessGraphLayoutServiceInterface {
  load(processId: string): GraphPositions {
    const raw = localStorage.getItem(this.key(processId));
    if (!raw) return {};
    let parsed: unknown;
    try { parsed = JSON.parse(raw); } catch { return {}; }
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {};
    return Object.fromEntries(Object.entries(parsed).filter((entry): entry is [string, { x: number; y: number }] => {
      const point = entry[1];
      return point && typeof point === 'object' && Number.isFinite(point.x) && Number.isFinite(point.y);
    }));
  }

  save(processId: string, positions: GraphPositions): void { localStorage.setItem(this.key(processId), JSON.stringify(positions)); }
  clear(processId: string): void { localStorage.removeItem(this.key(processId)); }
  private key(processId: string): string { return `todograph.process-layout.v1.${processId}`; }
}
