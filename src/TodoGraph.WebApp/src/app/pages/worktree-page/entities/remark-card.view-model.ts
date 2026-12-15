import type { ReviewCodeViewModel } from './review-code.view-model';
import type { RemarkTone } from '../../../shared/plugins/remarks/remark-source.interface';

export interface RemarkCardViewModel {
  id: string; sourceId: string; sourceLabel: string; ordinal: number;
  sourceIcon: string; sourceTone: 'local' | 'external';
  createdAt: string; dateLabel: string;
  text: string; format: 'plain' | 'markdown'; author: string | null;
  path: string | null; fileName: string; lineLabel: string; lineCode: string;
  statusText: string; statusTone: RemarkTone; statusIcon: string; externalStatus: string | null;
  closedLocally: boolean; localStatusLabel: string;
  code: ReviewCodeViewModel | null; codeMessage: string | null; codeLoading: boolean;
}
