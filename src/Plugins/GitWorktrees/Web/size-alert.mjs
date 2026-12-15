const persistenceFailure = 'Не удалось сохранить снимок. Проверьте доступ и свободное место; данные на экране оставлены.';

/** Owner-specific wording. The shared alert knows nothing about snapshots or Git. */
export function sizeAlertMessage(error, snapshot) {
  const reason = error === persistenceFailure
    ? 'Не удалось сохранить снимок. Проверьте доступ к хранилищу и свободное место.'
    : String(error ?? '');
  const hasMeasurements = snapshot?.worktrees?.some(row => Number.isSafeInteger(row.bytes) && row.bytes >= 0 && row.observedAt);
  return reason + '\n' + (hasMeasurements
    ? 'Показаны последние успешные замеры; их актуальность не подтверждена.'
    : 'Успешных замеров пока нет.');
}
