import type { CSSProperties } from 'react';

export const connectionInputStyle: CSSProperties = {
  width: '100%',
  backgroundColor: 'var(--bg-primary)',
  border: '1px solid var(--border-color)',
  borderRadius: '4px',
  color: 'var(--text-primary)',
  padding: '7px 10px',
  fontSize: '12px',
  outline: 'none',
};

export const connectionSelectStyle: CSSProperties = {
  backgroundColor: 'var(--bg-primary)',
  border: '1px solid var(--border-color)',
  borderRadius: '4px',
  color: 'var(--text-primary)',
  padding: '5px 8px',
  fontSize: '12px',
  cursor: 'pointer',
};

export const connectionLabelStyle: CSSProperties = {
  display: 'block',
  marginBottom: '3px',
  fontSize: '11px',
  color: 'var(--text-secondary)',
};
