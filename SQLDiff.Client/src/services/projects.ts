import type { ConnectionConfig } from '../types/profiles';

export interface ComparisonProject {
  id: string;
  name: string;
  sourceProfileId?: string;
  targetProfileId?: string;
  source: ConnectionConfig;
  target: ConnectionConfig;
  selectedItemIds: string[];
  hasSelection: boolean;
  search: string;
  typeFilter: string;
  statusFilter: string;
  riskFilter: string;
}

export interface ProjectData {
  projects: ComparisonProject[];
  workspace: ComparisonProject[];
  activeTabId: string;
}

export const withoutPassword = (config: ConnectionConfig): ConnectionConfig => ({ ...config, password: '' });

export async function projectRequest(path = '', method = 'GET', body?: unknown): Promise<ProjectData | undefined> {
  const response = await fetch('/api/projects' + path, {
    method,
    headers: { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body)
  });
  if (!response.ok) throw new Error('Could not save or load comparison projects. Your current tabs remain open.');
  return response.status === 204 ? undefined : response.json();
}
