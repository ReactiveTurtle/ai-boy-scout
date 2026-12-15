export interface ProjectExtensionModel {
  projectId: string;
  pluginId: string;
  element: string;
  epoch: number;
  projectName: string | null;
  repositoryPath: string | null;
  projectError: string | null;
}
