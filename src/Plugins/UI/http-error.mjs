// ASP.NET endpoints can return domain errors, ProblemDetails, validation errors,
// or an empty 400 when JSON binding fails before the endpoint filter is invoked.
export function pluginHttpError(status, value) {
  const text = candidate => typeof candidate === 'string' && candidate.trim() ? candidate.trim() : null;
  const reason = text(value?.error) ?? text(value?.detail) ?? text(value?.message);
  if (reason) return reason;
  if (value?.errors && typeof value.errors === 'object') {
    const errors = Object.values(value.errors).flat().map(text).filter(Boolean);
    if (errors.length) return [...new Set(errors)].join(' ');
  }
  if (status === 400) return 'Сервер отклонил запрос (HTTP 400). Обновите страницу. Если ошибка повторится, проверьте, что интерфейс и сервер TodoGraph обновлены вместе.';
  if (status === 403) return 'Действие недоступно (HTTP 403). Проверьте, включён ли плагин для этого проекта.';
  if (status === 404) return 'Запрошенная операция или объект не найдены (HTTP 404). Обновите страницу.';
  if (status === 409) return 'Состояние изменилось или действие уже выполняется (HTTP 409). Обновите данные перед повторным действием.';
  if (status >= 500) return `Сервер временно не может подтвердить действие (HTTP ${status}). Проверьте его состояние перед повторной отправкой.`;
  return text(value?.title) ?? `Не удалось выполнить запрос (HTTP ${status}).`;
}
