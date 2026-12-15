import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { AiProfilesServiceInterface } from './ai-profiles.service.interface';

@Injectable({ providedIn: 'root' })
export class AiProfilesService implements AiProfilesServiceInterface {
  private readonly http = inject(HttpClient);
  async request<T>(path: string, body?: unknown): Promise<T> {
    try { return await firstValueFrom(body === undefined ? this.http.get<T>(path) : this.http.put<T>(path, body)); }
    catch (error) {
      const value = error as { error?: { error?: string; detail?: string } };
      throw new Error(value.error?.error ?? value.error?.detail ?? 'Настройка недоступна. Проверьте соединение и повторите.');
    }
  }
}
