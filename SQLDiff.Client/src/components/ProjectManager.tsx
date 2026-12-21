import { useState } from 'react';
import type { ComparisonProject } from '../services/projects';

interface Props {
  projects: ComparisonProject[];
  disabled: boolean;
  onSave: (name: string) => Promise<void>;
  onOpen: (project: ComparisonProject) => void;
  onDelete: (id: string) => Promise<void>;
}

export default function ProjectManager({ projects, disabled, onSave, onOpen, onDelete }: Props) {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  async function run(action: () => Promise<void>) {
    setBusy(true); setError('');
    try { await action(); } catch (e) { setError(String(e)); } finally { setBusy(false); }
  }
  const button = { padding: '7px 10px', color: 'var(--text-primary)', background: 'var(--bg-tertiary)', border: '1px solid var(--border-color)', borderRadius: '4px', cursor: 'pointer' };
  return <div style={{ position: 'relative' }}>
    <button style={button} onClick={() => setOpen(!open)}>Projects</button>
    {open && <section aria-label="Comparison projects" style={{ position: 'absolute', right: 0, top: '100%', marginTop: 8, zIndex: 110, width: 340, padding: 16, background: 'var(--bg-secondary)', border: '1px solid var(--border-color)', borderRadius: 6, boxShadow: '0 4px 16px #0008' }}>
      <div style={{ display: 'flex', justifyContent: 'space-between', marginBottom: 12 }}><strong>Comparison projects</strong><button style={button} onClick={() => setOpen(false)} aria-label="Close projects">×</button></div>
      <p style={{ fontSize: 12, color: 'var(--text-secondary)' }}>Save connections, filters, and object selections. Recompare after opening. Passwords are kept only in profiles when requested.</p>
      <form onSubmit={e => { e.preventDefault(); void run(async () => { await onSave(name.trim()); setName(''); }); }} style={{ display: 'flex', gap: 6 }}>
        <input aria-label="Project name" placeholder="Project name" value={name} onChange={e => setName(e.target.value)} maxLength={120} style={{ minWidth: 0, flex: 1, color: 'var(--text-primary)', background: 'var(--bg-primary)', border: '1px solid var(--border-color)', padding: 8 }} />
        <button style={button} disabled={disabled || busy || !name.trim()} type="submit">Save current</button>
      </form>
      {error && <p role="alert" style={{ color: 'var(--error-color)', fontSize: 12 }}>{error}</p>}
      <div style={{ maxHeight: 250, overflowY: 'auto', marginTop: 12 }}>
        {projects.length === 0 && <p style={{ fontSize: 12 }}>No saved projects yet.</p>}
        {projects.map(p => <div key={p.id} style={{ display: 'flex', alignItems: 'center', gap: 8, padding: '8px 0', borderTop: '1px solid var(--border-color)' }}>
          <div style={{ flex: 1, minWidth: 0, overflowWrap: 'anywhere' }}><strong style={{ fontSize: 13 }}>{p.name}</strong><div style={{ fontSize: 11, color: 'var(--text-secondary)' }}>{p.source.database} → {p.target.database}</div></div>
          <button style={button} disabled={busy || disabled} onClick={() => { onOpen(p); setOpen(false); }}>Open</button>
          <button style={button} disabled={busy || disabled} aria-label={'Delete ' + p.name} onClick={() => { if (window.confirm(`Delete project "${p.name}"?`)) void run(() => onDelete(p.id)); }}>Delete</button>
        </div>)}
      </div>
    </section>}
  </div>;
}
