import type { ConnectionConfig } from '../types/profiles';
import { connectionInputStyle, connectionLabelStyle, connectionSelectStyle } from './connectionControlStyles';

export default function ProviderFields({ value, onChange }: { value: ConnectionConfig; onChange: (value: ConnectionConfig) => void }) {
  const provider = value.provider || 'SqlServer';
  return <div style={{ display: 'grid', gridTemplateColumns: 'minmax(0, 2fr) minmax(0, 1fr)', gap: 10 }}>
    <label style={{ minWidth: 0 }}><span style={connectionLabelStyle}>Provider</span><select aria-label="Database provider" value={provider} style={{ ...connectionSelectStyle, width: '100%', padding: '7px 10px' }} onChange={e => onChange({
      ...value, provider: e.target.value as ConnectionConfig['provider'], port: undefined, authentication: e.target.value === 'SqlServer' ? 'Integrated' : 'Password',
      useSqlAuthentication: e.target.value !== 'SqlServer', username: '', password: '', credentialProfileId: undefined,
    })}>
      <option value="SqlServer">SQL Server</option><option value="PostgreSql">PostgreSQL</option><option value="MySql">MySQL</option><option value="MariaDb">MariaDB</option>
    </select></label>
    <label style={{ minWidth: 0 }}><span style={connectionLabelStyle}>Port</span><input aria-label="Database port" type="number" min={1} max={65535} placeholder={provider === 'PostgreSql' ? '5432' : provider === 'SqlServer' ? 'Auto' : '3306'} value={value.port ?? ''}
      style={connectionInputStyle} onChange={e => onChange({ ...value, port: e.target.value ? Number(e.target.value) : undefined, credentialProfileId: undefined, password: '' })} /></label>
  </div>;
}
