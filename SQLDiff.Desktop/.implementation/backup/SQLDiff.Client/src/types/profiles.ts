export interface ConnectionConfig {
  credentialProfileId?: string;
  server: string;
  database: string;
  useSqlAuthentication: boolean;
  username: string;
  password: string;
  trustServerCertificate: boolean;
  encrypt: boolean;
  multiSubnetFailover: boolean;
  connectionTimeout?: number;
}

export type EnvironmentType = 'Development' | 'Testing' | 'Staging' | 'Production';

export interface ConnectionProfile {
  rememberPassword?: boolean;
  id: string;
  name: string;
  environment: EnvironmentType;
  config: ConnectionConfig;
  updatedAt: string;
}

export interface RecentConnection {
  server: string;
  database: string;
  useSqlAuthentication: boolean;
  username: string;
  lastUsed: string;
}
