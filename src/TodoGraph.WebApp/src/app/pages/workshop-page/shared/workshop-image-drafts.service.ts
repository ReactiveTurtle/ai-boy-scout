import { WorkshopImageDraftsServiceInterface } from './workshop-image-drafts.service.interface';

// Blob snapshots do not fit sessionStorage quotas. Native IndexedDB needs no new dependency.
export class WorkshopImageDraftsService implements WorkshopImageDraftsServiceInterface {
  read(key: string): Promise<readonly File[]> { return this.transaction('readonly', store => store.get(key)).then(files => files ?? []); }
  write(key: string, files: readonly File[]): Promise<void> {
    return this.transaction('readwrite', store => files.length ? store.put([...files], key) : store.delete(key)).then(() => undefined);
  }
  private async transaction(mode: IDBTransactionMode, action: (store: IDBObjectStore) => IDBRequest): Promise<any> {
    const db = await new Promise<IDBDatabase>((resolve, reject) => {
      const request = indexedDB.open('todograph-workshop-images', 1);
      request.onupgradeneeded = () => request.result.createObjectStore('files');
      request.onsuccess = () => resolve(request.result);
      request.onerror = () => reject(request.error);
      request.onblocked = () => reject(new Error('Закройте старую вкладку мастерской и повторите загрузку вложений.'));
    });
    try {
      return await new Promise((resolve, reject) => {
        const transaction = db.transaction('files', mode), request = action(transaction.objectStore('files'));
        transaction.oncomplete = () => resolve(request.result);
        transaction.onabort = () => reject(transaction.error ?? new Error('Вложения не сохранены.'));
        transaction.onerror = () => reject(transaction.error);
      });
    } finally { db.close(); }
  }
}
