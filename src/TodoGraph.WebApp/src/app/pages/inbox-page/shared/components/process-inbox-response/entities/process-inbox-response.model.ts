import { OpenCodeInboxItemModel, ProcessInboxDetailsModel } from '../../../../../../shared/models/todo-graph.models';

export interface ProcessInboxResponseModel {
  item: OpenCodeInboxItemModel | null;
  details: ProcessInboxDetailsModel | null;
  response: string;
  values: Record<string, string>;
  loading: boolean;
  busy: 'reply' | 'reformulate' | 'action' | 'continue' | null;
  submitted: boolean;
  error: string | null;
}

export const emptyProcessInboxResponseModel = (): ProcessInboxResponseModel => ({
  item: null, details: null, response: '', values: {}, loading: true, busy: null, submitted: false, error: null,
});
