const readTimeout = 'Фоновое чтение не завершилось вовремя. Повторите обновление.';

/** Wording belongs to the worktree list, not the shared background reader. */
export function catalogErrorReason(error) {
  return error === readTimeout ? 'Обновление заняло слишком много времени.' : String(error ?? '');
}
