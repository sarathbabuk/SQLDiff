import { useEffect, useRef, useState } from 'react';
import type { ConnectionConfig } from '../types/profiles';

type Mapping = { sourceSchema: string; sourceTable: string; targetSchema: string; targetTable: string };
type Assessment = { canApprove: boolean; issues: { severity: string; object: string; message: string }[]; tables: { createSql: string; postCopySql: string[] }[]; manualObjects: { schema: string; name: string; kind: string; definition: string }[]; captureInstructions: string[]; estimatedBytes: number };
type Plan = { id: string; hash: string; expires: string; assessment: Assessment };
type Job = { id: string; planHash: string; sourceProvider: string; sourceServer: string; sourceDatabase: string; targetProvider: string; targetServer: string; targetDatabase: string; mode: string; state: string; requestedAction: string; rowsCopied: number; rowsPerSecond: number; currentTable?: string; captureLagSeconds?: number; message: string; recoveryInstructions: string };
async function api<T>(path: string, body?: unknown): Promise<T> {
  const response = await fetch('/api/migrations/' + path, body === undefined ? undefined : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  const data = await response.json(); if (!response.ok) throw new Error(data.message || 'Migration request failed.'); return data as T;
}
const style = { padding: 8, borderRadius: 4, border: '1px solid var(--border-color)', background: 'var(--bg-secondary)', color: 'var(--text-primary)' };

export default function MigrationManager({ source, target }: { source: ConnectionConfig; target: ConnectionConfig }) {
  const [open, setOpen] = useState(false), [busy, setBusy] = useState(false), [error, setError] = useState('');
  const [mode, setMode] = useState('LowDowntime'), [mappings, setMappings] = useState<Mapping[]>([]), [manual, setManual] = useState(false);
  const [assessment, setAssessment] = useState<Assessment | null>(null), [plan, setPlan] = useState<Plan | null>(null), [jobs, setJobs] = useState<Job[]>([]);
  const [confirmation, setConfirmation] = useState(''), [risk, setRisk] = useState(false), [paused, setPaused] = useState(false), [exclusive, setExclusive] = useState(false);
  const [selectedJob, setSelectedJob] = useState('');
  const signature = JSON.stringify({ source, target, mode, mappings, manual });
  const latestSignature = useRef(signature); latestSignature.current = signature;
  async function sessionApi<T>(path: string, body?: unknown): Promise<T> {
    const expected = latestSignature.current; const data = await api<T>(path, body);
    if (latestSignature.current !== expected) throw new Error('Connection or migration settings changed during the request. Assess again.');
    return data;
  }
  const connectionSignature = JSON.stringify({ source, target });
  useEffect(() => { setMappings([]); setConfirmation(''); setRisk(false); setPaused(false); setExclusive(false); }, [connectionSignature]);
  useEffect(() => { setPlan(null); setAssessment(null); setRisk(false); }, [signature]);
  useEffect(() => {
    if (!open) return;
    let mounted = true;
    const refresh = () => api<Job[]>('jobs').then(data => { if (mounted) setJobs(data); }).catch(() => { if (mounted) setError('Could not refresh migration jobs.'); });
    void refresh(); const timer = window.setInterval(() => { void refresh(); }, 2000);
    return () => { mounted = false; window.clearInterval(timer); };
  }, [open]);
  async function perform(action: () => Promise<void>) { setBusy(true); setError(''); try { await action(); setJobs(await api<Job[]>('jobs')); } catch (e) { setError(e instanceof Error ? e.message : 'Operation failed.'); } finally { setBusy(false); } }
  const request = { source, target, mode, mappings, acceptManualCodeConversion: manual };
  const approval = (hash: string) => ({ planHash: hash, targetDatabaseConfirmation: confirmation, acknowledgeRisk: risk, sourceWritesPaused: paused, targetExclusive: exclusive });
  const pair = `${source.provider || 'SqlServer'}->${target.provider || 'SqlServer'}`;
  const validPair = pair === 'SqlServer->MySql' || pair === 'MySql->SqlServer';
  const active = jobs.find(j => j.id === selectedJob);
  return <>
    <button style={style} onClick={() => setOpen(true)}>Database migration</button>
    {open && <div role="dialog" aria-modal="true" aria-label="Database migration" style={{ position: 'fixed', inset: 28, zIndex: 2000, overflow: 'auto', background: 'var(--bg-primary)', border: '1px solid var(--border-color)', borderRadius: 10, padding: 24, boxShadow: '0 12px 60px #0008' }}>
      <header style={{ display: 'flex', justifyContent: 'space-between' }}><h2>Database migration</h2><button style={style} disabled={busy} onClick={() => setOpen(false)}>Close</button></header>
      <p>Assess → Map → Approve → Copy → Catch up → Validate → Cut over</p>
      <p><strong>{pair}</strong> · {source.database} → {target.database}. Configure connections in the main screen. Jobs continue when this window closes.</p>
      <p>Internal preview. Cross-engine live qualification is pending. Low-downtime execution is blocked; offline migration requires source writes paused until cutover. Database code needs manual conversion.</p>
      {error && <p role="alert" style={{ color: 'var(--error-color, #d44)' }}>{error}</p>}
      {!validPair && <p role="alert">Select SQL Server → MySQL or MySQL → SQL Server for the first migration release.</p>}
      <fieldset disabled={busy} style={{ border: '1px solid var(--border-color)', padding: 16 }}>
        <legend>Assessment and mapping</legend>
        <label>Migration mode <select style={style} value={mode} onChange={e => setMode(e.target.value)}><option value="LowDowntime">Low downtime — qualification blocked</option><option value="Offline">Offline — pause writes for the whole migration</option></select></label>{' '}
        <button style={style} disabled={!validPair} onClick={() => void perform(async () => {
          const data = await sessionApi<{ tables: { schema: string; name: string }[] }>('catalog', source);
          setMappings(data.tables.map(t => ({ sourceSchema: t.schema, sourceTable: t.name, targetSchema: target.provider === 'MySql' ? target.database : 'dbo', targetTable: target.provider === 'MySql' ? t.name.toLowerCase() : t.name })));
        })}>Load source tables</button>
        {mappings.length > 0 && <table style={{ width: '100%', marginTop: 12 }}><thead><tr><th>Source</th><th>Target schema/database</th><th>Target table</th></tr></thead><tbody>{mappings.map((m, i) => <tr key={`${m.sourceSchema}.${m.sourceTable}`}><td>{m.sourceSchema}.{m.sourceTable}</td>
          <td><input aria-label={`Target schema for ${m.sourceTable}`} style={style} value={m.targetSchema} onChange={e => setMappings(all => all.map((v, n) => n === i ? { ...v, targetSchema: e.target.value } : v))} /></td>
          <td><input aria-label={`Target table for ${m.sourceTable}`} style={style} value={m.targetTable} onChange={e => setMappings(all => all.map((v, n) => n === i ? { ...v, targetTable: e.target.value } : v))} /></td></tr>)}</tbody></table>}
        <p><label><input type="checkbox" checked={manual} onChange={e => setManual(e.target.checked)} /> I will manually convert and verify views, routines and triggers.</label></p>
        <button style={style} disabled={!validPair || mappings.length === 0} onClick={() => void perform(async () => { setPlan(null); setAssessment(await sessionApi<Assessment>('assessment', request)); })}>Assess migration</button>{' '}
        <button style={style} disabled={!assessment?.canApprove} onClick={() => void perform(async () => { setPlan(await sessionApi<Plan>('plans', request)); setRisk(false); setConfirmation(''); })}>Create immutable plan</button>
      </fieldset>
      {assessment && <section><h3>Assessment</h3><p>Estimated source size: {(assessment.estimatedBytes / 1024 ** 3).toFixed(2)} GB</p>
        <ul>{assessment.issues.map((i, n) => <li key={n}><strong>{i.severity}: {i.object}</strong> — {i.message}</li>)}</ul>
        {assessment.issues.length === 0 && <p>No assessment blockers found for the implemented conversion subset.</p>}
        <details><summary>Capture setup instructions</summary><ul>{assessment.captureInstructions.map(t => <li key={t}>{t}</li>)}</ul></details>
        <details><summary>Database code requiring manual conversion ({assessment.manualObjects.length})</summary>{assessment.manualObjects.map((o, i) => <section key={i}><strong>{o.kind}: {o.schema}.{o.name}</strong><pre style={{ whiteSpace: 'pre-wrap' }}>{o.definition}</pre></section>)}</details>
      </section>}
      {plan && <section><h3>Review plan</h3><p>Plan {plan.id} · expires {new Date(plan.expires).toLocaleString()}</p><p style={{ overflowWrap: 'anywhere' }}>Hash: {plan.hash}</p>
        <pre style={{ whiteSpace: 'pre-wrap', ...style }}>{plan.assessment.tables.map(t => t.createSql + '\n' + t.postCopySql.join('\n')).join('\n\n')}</pre>
      </section>}
      <fieldset disabled={busy} style={{ marginTop: 16, padding: 16, border: '1px solid var(--border-color)' }}><legend>Approval / resume / cutover confirmation</legend>
        <label>Exact target database <input style={style} value={confirmation} onChange={e => setConfirmation(e.target.value)} autoComplete="off" /></label>
        <p><label><input type="checkbox" checked={risk} onChange={e => setRisk(e.target.checked)} /> I reviewed the mappings, immutable plan and recovery limitations.</label></p>
        <p><label><input type="checkbox" checked={paused} onChange={e => setPaused(e.target.checked)} /> Source application writes are paused and will remain paused for offline migration.</label></p>
        <p><label><input type="checkbox" checked={exclusive} onChange={e => setExclusive(e.target.checked)} /> The target is reserved exclusively for this migration.</label></p>
        <button style={style} disabled={!plan || !risk || !exclusive || (mode === 'Offline' && !paused) || confirmation !== target.database} onClick={() => void perform(async () => {
          if (!plan) return; const created = await sessionApi<Job>(`plans/${plan.id}/approve`, approval(plan.hash)); setSelectedJob(created.id); setPlan(null); setRisk(false);
        })}>Approve job</button>
      </fieldset>
      <section><h3>Durable jobs</h3><select style={style} aria-label="Migration job" value={selectedJob} onChange={e => setSelectedJob(e.target.value)}><option value="">Select a job</option>{jobs.map(j => <option key={j.id} value={j.id}>{j.id} — {j.state}</option>)}</select>
        {active && <><p><strong>{active.sourceProvider}: {active.sourceServer}/{active.sourceDatabase} → {active.targetProvider}: {active.targetServer}/{active.targetDatabase}</strong> · {active.mode}</p>
          <p><strong>{active.state}</strong> · {active.rowsCopied.toLocaleString()} rows · {active.rowsPerSecond.toFixed(0)} rows/s · capture lag: {active.captureLagSeconds == null ? 'not applicable' : active.captureLagSeconds + 's'}</p><p>{active.currentTable}</p><p>{active.message}</p><p>{active.recoveryInstructions}</p>
          <p style={{ overflowWrap: 'anywhere' }}>Approved plan hash: {active.planHash}</p>
          <button style={style} disabled={busy} onClick={() => void perform(async () => { const saved = await api<Plan>(`jobs/${active.id}/plan`); setAssessment(saved.assessment); })}>Inspect saved assessment</button>
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>{['start', 'pause', 'resume', 'abort', 'cutover'].map(action => <button key={action} disabled={busy || (action === 'start' && active.state !== 'Approved') || (action === 'cutover' && active.state !== 'AwaitingCutover')} style={style} onClick={() => void perform(async () => {
            await api(`jobs/${active.id}/${action}`, action === 'resume' || action === 'cutover' ? approval(active.planHash) : {});
          })}>{action === 'cutover' ? 'Validate and approve cutover' : action.charAt(0).toUpperCase() + action.slice(1)}</button>)}</div>
        </>}
      </section>
    </div>}
  </>;
}
