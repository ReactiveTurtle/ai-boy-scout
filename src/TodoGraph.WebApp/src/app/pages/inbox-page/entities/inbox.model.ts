export type InboxFilter = 'attention' | 'all' | 'completed';

export interface InboxSessionReplyDraft { open: boolean; text: string; }

export interface ProcessInboxPresentation {
  label: string;
  heading: string;
  message: string;
  icon: string;
  tone: 'waiting' | 'error' | 'completed' | 'stopped';
}

export interface InboxPageModel {
  sessionReplyDrafts: Record<string, InboxSessionReplyDraft>;
  submittingRequestId: string | null;
  actionError: string | null;
  filter: InboxFilter;
  query: string;
  checkingConnection: boolean;
  connectionCheck: { signature: string; checkedAt: number; reachable: boolean } | null;
}

export function emptyInboxPageModel(): InboxPageModel {
  return {
    sessionReplyDrafts: {},
    submittingRequestId: null,
    actionError: null,
    filter: 'attention',
    query: '',
    checkingConnection: false,
    connectionCheck: null,
  };
}
