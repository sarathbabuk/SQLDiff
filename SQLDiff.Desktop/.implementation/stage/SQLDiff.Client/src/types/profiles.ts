export interface ConnectionConfig {
  provider?: 'SqlServer' | 'PostgreSql' | 'MySql' | 'MariaDb';
  port?: number;
  authentication?: 'Legacy' | 'Integrated' | 'Password';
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
  provider?: ConnectionConfig['provider'];
  port?: number;
  server: string;
  database: string;
  useSqlAuthentication: boolean;
  username: string;
  lastUsed: string;
}
