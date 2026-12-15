export interface WorkshopOwner { id: string; name: string; projectId: string | null; directory: string | null; error: string | null; }
export interface WorkshopAiModel { id: string; name: string; providerId: string; variants: string[]; }
export interface WorkshopChat { id: string; projectId: string; directory: string; title: string; createdAt: string; status: string | null; }
export interface WorkshopExecution { id: number; status: string; revision: number; error: string | null; result: { outcome?: string; summary: string; evidence: string } | null; }
export interface WorkshopCheckReport { requestId: string; plugin: string; revision: string; status: string; message: string; checks: { name: string; passed: boolean }[]; limits: string[]; diagnostics: string; inboxRequestId: number | null; setupMessage?: string | null; canCloseSetup?: boolean; }
export interface WorkshopBuildWriteReport { requestId: string; key: string; plugin: string; status: string; message: string; fingerprint: string; files: string[]; requestMessage: string; inboxRequestId: number | null; repairRequestId?: number | null; repairMessage?: string | null; }
export interface WorkshopIntegrationView { report: WorkshopBuildWriteReport; requestStatus: string | null; reply: string | null; actions: string[]; notice: string | null; }
export interface WorkshopTurn { input: { requestId: string; text: string; model: string; variant: string | null; images?: { name: string; contentType: string; bytes: number; sha256: string }[] }; execution: WorkshopExecution | null; rejection: string | null; checks?: WorkshopCheckReport[]; integrations?: WorkshopBuildWriteReport[]; }
export interface WorkshopChatView { chat: WorkshopChat; turns: WorkshopTurn[]; sendingUnconfirmed: boolean; }
export interface WorkshopList { owners: WorkshopOwner[]; items: WorkshopChat[]; }
export interface WorkshopDiff { attribution: string; repositories: { name: string; directory: string; staged: WorkshopChanges; unstaged: WorkshopChanges }[]; }
export interface WorkshopChanges { state: string; message: string | null; warning: string | null; files: { path: string; status: string; patch: string | null; message: string | null }[]; }
export interface WorkshopPermission { id: number; action: string; resources: string[]; reason: string | null; state: string; decision: string | null; telegramDelivered: boolean; parameters?: Record<string, string> | null; canReconcile?: boolean; }
export interface WorkshopAccess { assignmentId: number | null; items: WorkshopPermission[]; }
export interface WorkshopIntent { path: string; body: Record<string, unknown> & { requestId: string }; kind: 'create' | 'send' | 'control'; selected: string; imageCount?: number; }
export interface WorkshopModel {
  models: WorkshopAiModel[]; projectId: string; selected: string; list: WorkshopList | null; view: WorkshopChatView | null;
  modelsLoading: boolean; modelsError: string; viewLoading: boolean;
  loading: boolean; busy: boolean; stale: boolean; error: string; notice: string; pending: WorkshopIntent | null; invalidIntent: boolean;
  delivery: 'idle' | 'sending' | 'checking' | 'unknown';
  model: string; variant: string; draft: string; changes: WorkshopDiff | null; changesLoading: boolean; changesError: string;
  access: WorkshopAccess | null; accessLoading: boolean; accessBusy: boolean; accessError: string;
  listUpdatedAt: number | null; viewUpdatedAt: number | null; accessUpdatedAt: number | null;
}
