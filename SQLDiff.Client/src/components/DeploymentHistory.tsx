import { useState } from 'react';
import { downloadFile } from '../services/reportGenerator';

interface RecordEntry { sequence: number; timestamp: string; actor: string; event: { planId: string; action: string; targetServer: string; targetDatabase: string; scriptHash: string; objects: string[]; allowDataLoss: boolean; outcome: string }; hash: string; }

export default function DeploymentHistory() {
  const [open, setOpen] = useState(false);
  const [records, setRecords] = useState<RecordEntry[]>([]);
  const [message, setMessage] = useState('');
  const [verified, setVerified] = useState(false);
  const [loading, setLoading] = useState(false);
  const [review, setReview] = useState<RecordEntry | null>(null);
  const [confirmation, setConfirmation] = useState('');
  const [note, setNote] = useState('');
  async function acknowledge() {
    if (!review) return;
    try {
      const response = await fetch('/api/audit/review', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ planId: review.event.planId, targetDatabaseConfirmation: confirmation, note }) });
      const result = await response.json(); if (!response.ok) throw new Error(result.message);
      setReview(null); await refresh();
    } catch (error) { setMessage(String(error)); }
  }
  const latest = new Map<string, number>(); records.forEach(r => { if (!latest.has(r.event.planId)) latest.set(r.event.planId, r.sequence); });
  const button = { color: 'var(--text-primary)', background: 'var(--bg-tertiary)', border: '1px solid var(--border-color)', borderRadius: 4, padding: '7px 10px', cursor: 'pointer' };
  async function refresh() {
    setLoading(true); setVerified(false); setMessage('');
    try {
      const response = await fetch('/api/audit'); const data = await response.json();
      if (!response.ok || !data.integrityVerified) throw new Error(data.message || 'Audit verification failed.');
      setRecords(data.records); setVerified(true); setMessage(`Integrity verified. Showing ${data.records.length} of ${data.total} records.`);
    } catch (error) { setRecords([]); setMessage(String(error)); }
    finally { setLoading(false); }
  }
  return <>
    <button style={button} onClick={() => { setOpen(true); void refresh(); }}>Deployment history</button>
    {open && <div role="dialog" aria-modal="true" aria-label="Deployment history" style={{ position: 'fixed', inset: 0, background: '#000b', zIndex: 1200, display: 'grid', placeItems: 'center' }}>
      <section style={{ width: 'min(1000px, 94vw)', maxHeight: '88vh', overflow: 'auto', padding: 20, background: 'var(--bg-secondary)', border: '1px solid var(--border-color)', borderRadius: 8 }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10 }}><h2 style={{ fontSize: 18 }}>Deployment history</h2><div style={{ display: 'flex', gap: 8 }}>
          <button style={button} disabled={loading} onClick={() => void refresh()}>Refresh</button>
          <button style={button} disabled={!verified} onClick={() => downloadFile('SQLDiff-audit.json', JSON.stringify({ exportedAt: new Date().toISOString(), integrityVerified: true, records }, null, 2), 'application/json')}>Export records</button>
          <button style={button} onClick={() => setOpen(false)}>Close</button>
        </div></div>
        <p role="status" style={{ color: verified ? 'var(--success-color)' : 'var(--warning-color)', fontSize: 12 }}>{loading ? 'Verifying history...' : message}</p>
        <p style={{ fontSize: 12, color: 'var(--text-secondary)' }}>Records stay on this Windows account. AppliedVerificationIncomplete, cancellation, or failure requires checking database state before retrying. Exported records are a copy; preserve the original audit directory for integrity verification.</p>
        {review && <section style={{ padding: 12, border: '1px solid var(--border-color)', marginBottom: 12 }}>
          <p>Record review of <strong>{review.event.targetDatabase}</strong> after inspecting database state. This acknowledgment does not restore or verify the database.</p>
          <input aria-label="Review target database" placeholder="Exact target database name" value={confirmation} onChange={e => setConfirmation(e.target.value)} />
          <textarea aria-label="Review note" placeholder="Describe the database state and action taken (20+ characters). Do not include secrets." value={note} maxLength={1000} onChange={e => setNote(e.target.value)} style={{ display: 'block', width: '100%', minHeight: 60, marginTop: 8 }} />
          <button style={button} disabled={confirmation !== review.event.targetDatabase || note.trim().length < 20} onClick={() => void acknowledge()}>Record acknowledgment</button>
          <button style={button} onClick={() => setReview(null)}>Cancel review</button>
        </section>}
        <table style={{ width: '100%', fontSize: 12, borderCollapse: 'collapse' }}><thead><tr>{['Time', 'Target', 'Action', 'Outcome', 'Plan'].map(name => <th key={name} style={{ padding: 8, textAlign: 'left' }}>{name}</th>)}</tr></thead>
          <tbody>{records.map(r => <tr key={r.sequence} style={{ borderTop: '1px solid var(--border-color)' }}>
            <td style={{ padding: 8 }}>{new Date(r.timestamp).toLocaleString()}</td><td>{r.event.targetServer}<br />{r.event.targetDatabase}</td><td>{r.event.action}</td><td>{r.event.outcome}{latest.get(r.event.planId) === r.sequence && ['Running', 'AppliedVerificationIncomplete', 'CancelledReviewRequired', 'FailedReviewRequired'].includes(r.event.outcome) && <button style={{ ...button, display: 'block', marginTop: 4 }} onClick={() => { setReview(r); setConfirmation(''); setNote(''); }}>Record review</button>}</td><td title={r.event.scriptHash} style={{ fontFamily: 'monospace' }}>{r.event.planId.slice(0, 12)}</td>
          </tr>)}</tbody></table>
      </section>
    </div>}
  </>;
}
