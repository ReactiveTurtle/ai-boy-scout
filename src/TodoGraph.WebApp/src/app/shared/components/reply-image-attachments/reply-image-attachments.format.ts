const sizeNumber = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 1 });
const bytesNumber = new Intl.NumberFormat('ru-RU');

export function attachmentFileSize(bytes: number): string {
  if (bytes < 1024) return bytesNumber.format(bytes) + ' Б';
  if (bytes < 1024 * 1024) return sizeNumber.format(bytes / 1024) + ' КиБ';
  return sizeNumber.format(bytes / (1024 * 1024)) + ' МиБ';
}
