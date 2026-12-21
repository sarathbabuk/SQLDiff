import { useEffect, useMemo, useRef, useState } from 'react';
import { Database, Download, Maximize, RefreshCw, X, ZoomIn, ZoomOut } from 'lucide-react';
import type { ConnectionConfig } from '../types/profiles';
import { diagramGeometry as geometry, filterDiagramTables, layoutDiagram, relationshipPath } from '../services/schemaDiagram';
import type { SchemaDiagramData } from '../services/schemaDiagram';
import { connectionInputStyle, connectionSelectStyle } from './connectionControlStyles';

const colors = { background: '#0f1115', card: '#161a22', stripe: '#191e28', border: '#30363d', text: '#e6edf3', muted: '#8d96a0', accent: '#38bdf8', key: '#d29922' };
const button = { color: 'var(--text-primary)', background: 'var(--bg-tertiary)', border: '1px solid var(--border-color)', borderRadius: 4, padding: '7px 10px', cursor: 'pointer', display: 'inline-flex', alignItems: 'center', gap: 6 };
const short = (text: string, limit: number) => { const characters = Array.from(text); return characters.length > limit ? characters.slice(0, limit - 1).join('') + '…' : text; };
const maximumVisibleTables = 60;

export default function SchemaDiagram({ source, target }: { source: ConnectionConfig; target: ConnectionConfig }) {
  const [open, setOpen] = useState(false), [side, setSide] = useState<'source' | 'target'>('source');
  const [data, setData] = useState<SchemaDiagramData | null>(null), [busy, setBusy] = useState(false), [error, setError] = useState('');
  const [search, setSearch] = useState(''), [schema, setSchema] = useState(''), [keysOnly, setKeysOnly] = useState(false), [selected, setSelected] = useState(''), [relatedOnly, setRelatedOnly] = useState(false), [zoom, setZoom] = useState(1);
  const request = useRef<AbortController | null>(null), generation = useRef(0), svg = useRef<SVGSVGElement | null>(null), viewport = useRef<HTMLDivElement | null>(null), closeButton = useRef<HTMLButtonElement | null>(null), launchButton = useRef<HTMLButtonElement | null>(null), dialog = useRef<HTMLDivElement | null>(null);
  const drag = useRef<{ pointer: number; x: number; y: number; left: number; top: number } | null>(null);
  const connection = side === 'source' ? source : target;
  const signature = JSON.stringify(connection);
  useEffect(() => {
    generation.current++; request.current?.abort(); setBusy(false); setData(null); setError(''); setSearch(''); setSchema(''); setSelected(''); setRelatedOnly(false);
  }, [signature, side]);
  useEffect(() => {
    if (!open) return;
    closeButton.current?.focus();
    return () => { generation.current++; request.current?.abort(); launchButton.current?.focus(); };
  }, [open]);
  function close() { request.current?.abort(); setBusy(false); setOpen(false); }
  async function generate() {
    request.current?.abort(); const controller = new AbortController(); request.current = controller;
    const id = ++generation.current; setBusy(true); setError('');
    try {
      const response = await fetch('/api/schema-diagram', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(connection), signal: controller.signal });
      const result = await response.json(); if (!response.ok) throw new Error([
        result.message || 'Schema metadata could not be read.',
        result.code ? `Code: ${result.code}${result.databaseErrorCode ? ' / ' + result.databaseErrorCode : ''}${result.stage ? ' (' + result.stage + ')' : ''}.` : '',
        result.reference ? `Reference: ${result.reference}` : '',
      ].filter(Boolean).join(' '));
      if (generation.current !== id) return;
      setData(result as SchemaDiagramData); setSelected(''); setRelatedOnly(false); setSearch(''); setSchema(''); setZoom(1);
    } catch (e) {
      if (generation.current === id && !controller.signal.aborted) setError(e instanceof Error ? e.message : 'Diagram generation failed.');
    } finally { if (generation.current === id) setBusy(false); }
  }
  const filtered = useMemo(() => data ? filterDiagramTables(data, search, schema, relatedOnly ? selected : undefined) : [], [data, search, schema, relatedOnly, selected]);
  const visible = filtered.slice(0, maximumVisibleTables);
  const layout = useMemo(() => layoutDiagram(visible, data?.relationships ?? [], keysOnly), [filtered, data, keysOnly]);
  const edges = useMemo(() => (data?.relationships ?? []).map((edge, i) => ({ edge, path: relationshipPath(edge, layout.nodes, i) })).filter(e => e.path != null), [data, layout]);
  const selectedTable = data?.tables.find(t => t.id === selected);
  const selectedRelationships = data?.relationships.filter(e => e.sourceTableId === selected || e.targetTableId === selected) ?? [];
  function fit() {
    const element = viewport.current; if (!element) return;
    setZoom(Math.max(0.02, Math.min(1.5, (element.clientWidth - 24) / layout.width, (element.clientHeight - 24) / layout.height)));
    element.scrollTo(0, 0);
  }
  useEffect(() => { if (data && open) fit(); }, [data, open]);
  function exportSvg() {
    if (!svg.current || !data) return;
    const clone = svg.current.cloneNode(true) as SVGSVGElement;
    clone.setAttribute('width', String(layout.width)); clone.setAttribute('height', String(layout.height)); clone.removeAttribute('style');
    const text = '<?xml version="1.0" encoding="UTF-8"?>\n' + new XMLSerializer().serializeToString(clone);
    const url = URL.createObjectURL(new Blob([text], { type: 'image/svg+xml;charset=utf-8' }));
    const link = document.createElement('a'); link.href = url; link.download = 'SQLDiff-schema-diagram.svg'; link.click(); window.setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
  return <>
    <button ref={launchButton} style={button} onClick={() => setOpen(true)}><Database size={14} /> Schema diagram</button>
    {open && <div style={{ position: 'fixed', inset: 0, background: '#000b', zIndex: 2200, padding: 20 }}>
      <div ref={dialog} role="dialog" aria-modal="true" aria-label="Schema diagram" onKeyDown={event => {
        if (event.key === 'Escape') { close(); return; }
        if (event.key !== 'Tab') return;
        const controls = Array.from(dialog.current?.querySelectorAll<HTMLElement>('button:not(:disabled), input, select, [tabindex="0"]') ?? []);
        if (event.shiftKey && document.activeElement === controls[0]) { event.preventDefault(); controls.at(-1)?.focus(); }
        else if (!event.shiftKey && document.activeElement === controls.at(-1)) { event.preventDefault(); controls[0]?.focus(); }
      }} style={{ height: '100%', background: 'var(--bg-primary)', border: '1px solid var(--border-color)', borderRadius: 8, display: 'flex', flexDirection: 'column', overflow: 'hidden' }}>
        <header style={{ padding: '14px 18px', display: 'flex', justifyContent: 'space-between', alignItems: 'center', borderBottom: '1px solid var(--border-color)' }}><h2 style={{ fontSize: 18 }}>Schema diagram</h2><button ref={closeButton} style={button} onClick={close}><X size={14} /> Close</button></header>
        <div style={{ padding: '12px 18px', display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap', borderBottom: '1px solid var(--border-color)' }}>
          <label>Connection <select aria-label="Diagram connection" style={{ ...connectionSelectStyle, padding: 7 }} value={side} onChange={e => setSide(e.target.value as 'source' | 'target')}><option value="source">Source</option><option value="target">Target</option></select></label>
          <span style={{ color: 'var(--text-secondary)', fontSize: 12 }}>{connection.provider || 'SqlServer'} · {connection.database || 'Choose a database in the main screen'}</span>
          <button style={button} disabled={busy || !connection.server || !connection.database} onClick={() => void generate()}><RefreshCw size={14} className={busy ? 'spin' : undefined} /> {busy ? 'Reading schema…' : data ? 'Refresh diagram' : 'Generate diagram'}</button>
          {busy && <button style={button} onClick={() => { request.current?.abort(); generation.current++; setBusy(false); }}>Cancel</button>}
          <span style={{ color: 'var(--text-secondary)', fontSize: 12 }}>Schema metadata only · no table rows are read or changed</span>
        </div>
        {error && <p role="alert" style={{ padding: '8px 18px', color: 'var(--error-color)' }}>{error}</p>}
        {data && <div style={{ padding: '10px 18px', display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap', borderBottom: '1px solid var(--border-color)' }}>
          <input aria-label="Filter diagram tables" placeholder="Find schema or table…" value={search} onChange={e => setSearch(e.target.value)} style={{ ...connectionInputStyle, width: 200 }} />
          <select aria-label="Filter diagram schema" style={connectionSelectStyle} value={schema} onChange={e => setSchema(e.target.value)}><option value="">All schemas</option>{[...new Set(data.tables.map(t => t.schema))].sort().map(s => <option key={s} value={s}>{s}</option>)}</select>
          <label><input type="checkbox" checked={keysOnly} onChange={e => setKeysOnly(e.target.checked)} /> Keys only</label>
          <label><input type="checkbox" disabled={!selected} checked={relatedOnly} onChange={e => setRelatedOnly(e.target.checked)} /> Selected table + neighbors</label>
          <button aria-label="Zoom out" style={button} onClick={() => setZoom(z => Math.max(0.02, z / 1.25))}><ZoomOut size={14} /></button><span>{Math.round(zoom * 100)}%</span><button aria-label="Zoom in" style={button} onClick={() => setZoom(z => Math.min(2, z * 1.25))}><ZoomIn size={14} /></button>
          <button style={button} onClick={fit}><Maximize size={14} /> Fit</button><button style={button} disabled={layout.nodes.length === 0} onClick={exportSvg}><Download size={14} /> Export SVG</button>
          <span style={{ color: 'var(--text-secondary)', fontSize: 12 }}>{visible.length} of {data.tables.length} tables · {edges.length} visible relationships</span>
        </div>}
        {data?.warnings.length ? <details style={{ padding: '6px 18px', color: 'var(--warning-color)', fontSize: 12 }}><summary>Metadata notices ({data.warnings.length})</summary><ul style={{ paddingLeft: 20 }}>{data.warnings.map((w, i) => <li key={i}>{w}</li>)}</ul></details> : null}
        {filtered.length > maximumVisibleTables && <p role="status" style={{ padding: '6px 18px', color: 'var(--warning-color)', fontSize: 12 }}>Showing the first {maximumVisibleTables} matching tables. Narrow the schema/search filter or select a table and show its neighbors to keep the diagram readable. SVG export includes the displayed tables.</p>}
        <div ref={viewport} role="region" aria-label="Schema diagram canvas" tabIndex={0} style={{ flex: 1, minHeight: 100, overflow: 'auto', background: colors.background, cursor: 'grab' }} onPointerDown={event => {
          if (event.button !== 0 || !viewport.current) return;
          drag.current = { pointer: event.pointerId, x: event.clientX, y: event.clientY, left: viewport.current.scrollLeft, top: viewport.current.scrollTop }; event.currentTarget.setPointerCapture(event.pointerId);
        }} onPointerMove={event => {
          if (!drag.current || !viewport.current || drag.current.pointer !== event.pointerId) return;
          viewport.current.scrollLeft = drag.current.left - event.clientX + drag.current.x; viewport.current.scrollTop = drag.current.top - event.clientY + drag.current.y;
        }} onPointerUp={event => { if (event.currentTarget.hasPointerCapture(event.pointerId)) event.currentTarget.releasePointerCapture(event.pointerId); drag.current = null; }} onPointerCancel={() => { drag.current = null; }}>
          {!data ? <p style={{ padding: 28, color: colors.muted }}>Choose a configured source or target connection, then generate its table relationship diagram.</p> : layout.nodes.length === 0 ? <p style={{ padding: 28, color: colors.muted }}>{data.tables.length ? 'No tables match the current filters.' : 'No visible tables were found. Verify the selected database and metadata permissions.'}</p> :
            <svg ref={svg} xmlns="http://www.w3.org/2000/svg" role="group" aria-label={`Schema diagram for ${data.database}`} width={layout.width * zoom} height={layout.height * zoom} viewBox={`0 0 ${layout.width} ${layout.height}`} style={{ display: 'block', userSelect: 'none' }} fontFamily="Segoe UI, Arial, sans-serif">
              <title>{data.database} — {data.provider} schema diagram</title><desc>Generated {data.generatedAt}. Arrows point from foreign-key columns to referenced key columns. Only visible tables are exported. Composite key pairs are listed in relationship tooltips. No inferred relationships or row data.</desc>
              <defs><marker id="schema-reference-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M 0 0 L 10 5 L 0 10 z" fill={colors.accent} /></marker></defs>
              <rect width={layout.width} height={layout.height} fill={colors.background} />
              <text x={24} y={28} fill={colors.text} fontSize={17} fontWeight={600}>{short(data.database, 70)} · {data.provider}</text><text x={24} y={49} fill={colors.muted} fontSize={12}>PK = primary key · FK = foreign key · ? = nullable · arrows point to referenced keys · {visible.length} tables / {edges.length} relationships</text>
              {edges.map(({ edge, path }) => <path key={edge.id} d={path!} fill="none" stroke={colors.accent} strokeWidth={selected && (edge.sourceTableId === selected || edge.targetTableId === selected) ? 2.8 : 1.5} opacity={selected && edge.sourceTableId !== selected && edge.targetTableId !== selected ? 0.2 : 0.8} markerEnd="url(#schema-reference-arrow)"><title>{edge.name}: ({edge.sourceColumns.join(', ')}) → {edge.targetSchema}.{edge.targetTable} ({edge.targetColumns.join(', ')}) · ON UPDATE {edge.updateRule} · ON DELETE {edge.deleteRule}</title></path>)}
              {layout.nodes.map(node => <g key={node.table.id} role="button" tabIndex={0} aria-label={`Select table ${node.table.schema}.${node.table.name}`} aria-pressed={selected === node.table.id} onPointerDown={() => setSelected(node.table.id)} onKeyDown={event => { if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); setSelected(node.table.id); } }}>
                <rect x={node.x} y={node.y} width={geometry.width} height={node.height} rx={6} fill={colors.card} stroke={selected === node.table.id ? colors.accent : colors.border} strokeWidth={selected === node.table.id ? 2 : 1} />
                <title>{node.table.schema}.{node.table.name} — {node.table.columns.length} columns</title>
                <text x={node.x + 12} y={node.y + 17} fill={colors.muted} fontSize={11}>{short(node.table.schema, 49)}</text><text x={node.x + 12} y={node.y + 35} fill={colors.text} fontSize={13} fontWeight={600}>{short(node.table.name, 45)}</text>
                <line x1={node.x} x2={node.x + geometry.width} y1={node.y + geometry.header} y2={node.y + geometry.header} stroke={colors.border} />
                {node.columns.length === 0 && <text x={node.x + 12} y={node.y + geometry.header + 17} fill={colors.muted} fontSize={11}>No key columns</text>}
                {node.columns.map((column, i) => { const y = node.y + geometry.header + i * geometry.row; return <g key={column.name}>
                  <title>{column.name}: {column.dataType} · {column.nullable ? 'NULL' : 'NOT NULL'}{column.isPrimaryKey ? ' · primary key' : ''}{column.isForeignKey ? ' · foreign key' : ''}</title>
                  {i % 2 === 1 && <rect x={node.x + 1} y={y} width={geometry.width - 2} height={geometry.row} fill={colors.stripe} />}
                  <text x={node.x + 10} y={y + 16} fill={column.isPrimaryKey ? colors.key : colors.accent} fontSize={9}>{[column.isPrimaryKey ? 'PK' : '', column.isForeignKey ? 'FK' : ''].filter(Boolean).join(' ')}</text>
                  <text x={node.x + 57} y={y + 16} fill={colors.text} fontSize={11}>{short(column.name, 23)}</text><text x={node.x + 220} y={y + 16} fill={colors.muted} fontSize={10}>{short(column.dataType, 19)}</text>{column.nullable && <text x={node.x + 345} y={y + 16} fill={colors.muted} fontSize={12}>?</text>}
                </g>; })}
              </g>)}
            </svg>}
        </div>
        {selectedTable && <details style={{ padding: '8px 18px', maxHeight: 180, overflow: 'auto', borderTop: '1px solid var(--border-color)', fontSize: 12 }}><summary>{selectedTable.schema}.{selectedTable.name} · {selectedTable.columns.length} columns · {selectedRelationships.length} relationships</summary><ul style={{ padding: '6px 20px' }}>{selectedRelationships.map(edge => <li key={edge.id}>{edge.name}: ({edge.sourceColumns.join(', ')}) → {edge.targetSchema}.{edge.targetTable} ({edge.targetColumns.join(', ')})</li>)}</ul></details>}
        <footer style={{ padding: '8px 18px', color: 'var(--text-secondary)', borderTop: '1px solid var(--border-color)', fontSize: 11 }}>Drag to pan, scroll to explore, or use Fit. Click a table to highlight its relationships. Diagrams show declared foreign keys; relationships are not guessed from column names.</footer>
      </div>
    </div>}
  </>;
}
