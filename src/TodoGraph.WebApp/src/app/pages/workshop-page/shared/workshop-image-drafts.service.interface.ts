export interface WorkshopImageDraftsServiceInterface {
  read(key: string): Promise<readonly File[]>;
  write(key: string, files: readonly File[]): Promise<void>;
}
