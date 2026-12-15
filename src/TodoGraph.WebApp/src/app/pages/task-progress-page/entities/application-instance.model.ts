import { ApplicationPortStopPlan, ApplicationReadinessReport, TaskApplicationStatus } from '../../../shared/models/application.models';
export interface ApplicationInstanceModel {
  status: TaskApplicationStatus | null;
  selectedComponents: string[];
  loading: boolean;
  busy: boolean;
  error: string | null;
  statusError: string | null;
  portStopPlan: ApplicationPortStopPlan | null;
  readiness: ApplicationReadinessReport | null;
  readinessError: string | null;
  checkingHttp: boolean;
}
