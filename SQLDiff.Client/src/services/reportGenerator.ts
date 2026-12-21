export interface DiffReportItem {
  id: string;
  name: string;
  type: string;
  status: 'Identical' | 'OnlyInSource' | 'OnlyInTarget' | 'Different';
  sourceDdl: string;
  targetDdl: string;
  syncScript: string;
  riskLevel?: 'None' | 'Low' | 'Medium' | 'High';
  riskReasons?: string[];
}

export interface ReportMetadata {
  sourceServer: string;
  sourceDatabase: string;
  sourceVersion: string;
  targetServer: string;
  targetDatabase: string;
  targetVersion: string;
  generatedAt: string;
}

export function downloadFile(filename: string, content: string, mimeType: string) {
  const blob = new Blob([content], { type: mimeType });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  document.body.removeChild(a);
  URL.revokeObjectURL(url);
}

export function generateHtmlReport(meta: ReportMetadata, items: DiffReportItem[]): string {
  const additions = items.filter(i => i.status === 'OnlyInSource').length;
  const modifications = items.filter(i => i.status === 'Different').length;
  const deletions = items.filter(i => i.status === 'OnlyInTarget').length;
  const identical = items.filter(i => i.status === 'Identical').length;

  const highRisk = items.filter(i => i.riskLevel === 'High').length;
  const mediumRisk = items.filter(i => i.riskLevel === 'Medium').length;
  const lowRisk = items.filter(i => i.riskLevel === 'Low').length;

  const rows = items.map(item => {
    const riskBadge = item.riskLevel && item.riskLevel !== 'None' 
      ? `<span class="badge risk-${item.riskLevel.toLowerCase()}">${item.riskLevel}</span>` 
      : '<span class="badge risk-none">None</span>';
    
    const reasons = (item.riskReasons || []).length > 0 
      ? `<div class="reasons">${item.riskReasons!.map(r => `<div>• ${escapeHtml(r)}</div>`).join('')}</div>`
      : '';

    return `
      <tr>
        <td class="obj-name"><strong>${escapeHtml(item.name)}</strong></td>
        <td>${escapeHtml(item.type)}</td>
        <td><span class="badge status-${item.status.toLowerCase()}">${item.status}</span></td>
        <td>${riskBadge}</td>
        <td>${reasons}</td>
      </tr>
    `;
  }).join('');

  return `<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8">
  <title>SQLDiff Comparison Report - ${escapeHtml(meta.targetDatabase)}</title>
  <style>
    body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Helvetica, Arial, sans-serif; background-color: #0f172a; color: #e2e8f0; margin: 0; padding: 30px; line-height: 1.5; }
    .container { max-width: 1200px; margin: 0 auto; background: #1e293b; border-radius: 8px; border: 1px solid #334155; padding: 24px; box-shadow: 0 10px 25px rgba(0,0,0,0.5); }
    h1 { margin-top: 0; color: #38bdf8; display: flex; align-items: center; gap: 10px; font-size: 24px; border-bottom: 1px solid #334155; padding-bottom: 16px; }
    .meta-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; margin-bottom: 24px; background: #0f172a; padding: 16px; border-radius: 6px; border: 1px solid #334155; }
    .meta-box h3 { margin: 0 0 6px 0; font-size: 13px; text-transform: uppercase; color: #94a3b8; letter-spacing: 0.5px; }
    .meta-box p { margin: 2px 0; font-size: 13px; }
    .stats-bar { display: flex; gap: 12px; margin-bottom: 24px; flex-wrap: wrap; }
    .stat-card { flex: 1; min-width: 140px; background: #0f172a; padding: 12px 16px; border-radius: 6px; border: 1px solid #334155; }
    .stat-label { font-size: 11px; text-transform: uppercase; color: #94a3b8; font-weight: 600; }
    .stat-val { font-size: 20px; font-weight: bold; margin-top: 4px; }
    table { width: 100%; border-collapse: collapse; margin-top: 16px; font-size: 13px; }
    th { background: #0f172a; text-align: left; padding: 10px 12px; border-bottom: 2px solid #334155; color: #94a3b8; }
    td { padding: 10px 12px; border-bottom: 1px solid #334155; vertical-align: top; }
    tr:hover { background-color: rgba(56, 189, 248, 0.05); }
    .badge { display: inline-block; padding: 2px 8px; border-radius: 4px; font-size: 11px; font-weight: 600; }
    .status-onlyinsource { background: rgba(56, 189, 248, 0.2); color: #38bdf8; }
    .status-different { background: rgba(245, 158, 11, 0.2); color: #f59e0b; }
    .status-onlyintarget { background: rgba(239, 68, 68, 0.2); color: #ef4444; }
    .status-identical { background: rgba(34, 197, 94, 0.2); color: #22c55e; }
    .risk-high { background: rgba(239, 68, 68, 0.25); color: #ef4444; border: 1px solid #ef4444; }
    .risk-medium { background: rgba(245, 158, 11, 0.25); color: #f59e0b; border: 1px solid #f59e0b; }
    .risk-low { background: rgba(56, 189, 248, 0.2); color: #38bdf8; }
    .risk-none { background: rgba(148, 163, 184, 0.1); color: #94a3b8; }
    .reasons { font-size: 11px; color: #fca5a5; margin-top: 4px; }
    .footer { margin-top: 30px; text-align: center; font-size: 12px; color: #64748b; }
  </style>
</head>
<body>
  <div class="container">
    <h1>SQLDiff Schema Comparison Report</h1>
    <div class="meta-grid">
      <div class="meta-box">
        <h3>Source Database</h3>
        <p><strong>Server:</strong> ${escapeHtml(meta.sourceServer)}</p>
        <p><strong>Database:</strong> ${escapeHtml(meta.sourceDatabase)}</p>
        <p><strong>Version:</strong> ${escapeHtml(meta.sourceVersion || 'N/A')}</p>
      </div>
      <div class="meta-box">
        <h3>Target Database</h3>
        <p><strong>Server:</strong> ${escapeHtml(meta.targetServer)}</p>
        <p><strong>Database:</strong> ${escapeHtml(meta.targetDatabase)}</p>
        <p><strong>Version:</strong> ${escapeHtml(meta.targetVersion || 'N/A')}</p>
      </div>
    </div>

    <div class="stats-bar">
      <div class="stat-card">
        <div class="stat-label">Total Objects</div>
        <div class="stat-val">${items.length}</div>
      </div>
      <div class="stat-card">
        <div class="stat-label">Additions</div>
        <div class="stat-val" style="color: #38bdf8;">${additions}</div>
      </div>
      <div class="stat-card">
        <div class="stat-label">Modifications</div>
        <div class="stat-val" style="color: #f59e0b;">${modifications}</div>
      </div>
      <div class="stat-card">
        <div class="stat-label">Deletions</div>
        <div class="stat-val" style="color: #ef4444;">${deletions}</div>
      </div>
      <div class="stat-card">
        <div class="stat-label">Identical</div>
        <div class="stat-val" style="color: #22c55e;">${identical}</div>
      </div>
      <div class="stat-card">
        <div class="stat-label">High Risk</div>
        <div class="stat-val" style="color: #ef4444;">${highRisk}</div>
      </div>
      <div class="stat-card">
        <div class="stat-label">Medium Risk</div>
        <div class="stat-val" style="color: #f59e0b;">${mediumRisk}</div>
      </div>
      <div class="stat-card">
        <div class="stat-label">Low Risk</div>
        <div class="stat-val" style="color: #38bdf8;">${lowRisk}</div>
      </div>
    </div>

    <h2>Differences Overview</h2>
    <table>
      <thead>
        <tr>
          <th>Object Name</th>
          <th>Type</th>
          <th>Status</th>
          <th>Risk</th>
          <th>Risk Details</th>
        </tr>
      </thead>
      <tbody>
        ${rows}
      </tbody>
    </table>

    <div class="footer">
      Generated by SQLDiff on ${escapeHtml(meta.generatedAt)}
    </div>
  </div>
</body>
</html>`;
}

export function generateMarkdownReport(meta: ReportMetadata, items: DiffReportItem[]): string {
  const additions = items.filter(i => i.status === 'OnlyInSource').length;
  const modifications = items.filter(i => i.status === 'Different').length;
  const deletions = items.filter(i => i.status === 'OnlyInTarget').length;
  const highRisk = items.filter(i => i.riskLevel === 'High').length;
  const mediumRisk = items.filter(i => i.riskLevel === 'Medium').length;

  let md = `# SQLDiff Schema Comparison Report\n\n`;
  md += `**Generated**: ${meta.generatedAt}\n\n`;
  md += `| Attribute | Source Database | Target Database |\n`;
  md += `|---|---|---|\n`;
  md += `| **Server** | \`${meta.sourceServer}\` | \`${meta.targetServer}\` |\n`;
  md += `| **Database** | \`${meta.sourceDatabase}\` | \`${meta.targetDatabase}\` |\n`;
  md += `| **SQL Server Version** | ${meta.sourceVersion || 'N/A'} | ${meta.targetVersion || 'N/A'} |\n\n`;

  md += `## Summary Metrics\n\n`;
  md += `- **Total Compared**: ${items.length}\n`;
  md += `- **Additions**: ${additions}\n`;
  md += `- **Modifications**: ${modifications}\n`;
  md += `- **Deletions**: ${deletions}\n`;
  md += `- **High Risk Items**: ${highRisk}\n`;
  md += `- **Medium Risk Items**: ${mediumRisk}\n\n`;

  md += `## Detailed Object Differences\n\n`;
  md += `| Object Name | Type | Status | Risk Level | Details |\n`;
  md += `|---|---|---|---|---|\n`;

  items.forEach(item => {
    const reasons = (item.riskReasons || []).join('; ');
    md += `| \`${item.name}\` | ${item.type} | **${item.status}** | ${item.riskLevel || 'None'} | ${reasons} |\n`;
  });

  return md;
}

export function generateCsvReport(items: DiffReportItem[]): string {
  const headers = ['Object Name', 'Type', 'Status', 'Risk Level', 'Risk Details'];
  const lines = [headers.join(',')];

  items.forEach(item => {
    const reasons = (item.riskReasons || []).join('; ');
    const row = [
      escapeCsv(item.name),
      escapeCsv(item.type),
      escapeCsv(item.status),
      escapeCsv(item.riskLevel || 'None'),
      escapeCsv(reasons)
    ];
    lines.push(row.join(','));
  });

  return lines.join('\n');
}

export function generateJsonReport(meta: ReportMetadata, items: DiffReportItem[]): string {
  return JSON.stringify({
    metadata: meta,
    summary: {
      total: items.length,
      additions: items.filter(i => i.status === 'OnlyInSource').length,
      modifications: items.filter(i => i.status === 'Different').length,
      deletions: items.filter(i => i.status === 'OnlyInTarget').length,
      highRisk: items.filter(i => i.riskLevel === 'High').length,
      mediumRisk: items.filter(i => i.riskLevel === 'Medium').length,
      lowRisk: items.filter(i => i.riskLevel === 'Low').length
    },
    diffItems: items
  }, null, 2);
}

function escapeHtml(str: string): string {
  return str
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#039;');
}

function escapeCsv(str: string): string {
  // Quoting alone does not prevent spreadsheets from evaluating a formula.
  const safe = /^[\s]*[=+@-]|^[\t\r\n]/.test(str) ? "'" + str : str;
  return '"' + safe.replace(/"/g, '""') + '"';
}
