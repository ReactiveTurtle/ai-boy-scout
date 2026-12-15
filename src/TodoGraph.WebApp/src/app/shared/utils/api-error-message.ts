import { HttpErrorResponse } from '@angular/common/http';

export function apiErrorMessage(error: unknown, fallback: string): string {
  if (error instanceof HttpErrorResponse) {
    if ((error.status === 400 || error.status === 409) && typeof error.error?.error === 'string') return error.error.error;
    if (error.status === 0) return 'Не удалось связаться с локальным API. Проверьте, что TodoGraph.Api запущен.';
    if (error.status === 403) return 'Операция запрещена.';
    if (error.status === 404) return 'Запрошенный объект не найден.';
    if (error.status === 501) return 'Эта функция недоступна в текущей системе.';
  }
  return fallback;
}
