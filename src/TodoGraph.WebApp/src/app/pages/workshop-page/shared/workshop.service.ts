import { Injectable } from '@angular/core';
import { WorkshopHttpError, WorkshopServiceInterface } from './workshop.service.interface';
@Injectable()
export class WorkshopService implements WorkshopServiceInterface {
  async request<T>(path: string, body?: unknown): Promise<T> {
    const multipart = body instanceof FormData;
    const response = await fetch(path, { method: body === undefined ? 'GET' : 'POST', ...(multipart ? {} : { headers: { 'Content-Type': 'application/json' } }), ...(body === undefined ? {} : { body: multipart ? body : JSON.stringify(body) }) });
    const value = await response.json().catch(() => ({}));
    if (!response.ok) throw new WorkshopHttpError(value.error ?? value.detail ?? `Сервер вернул ошибку ${response.status}.`, response.status, value);
    return value as T;
  }
}
