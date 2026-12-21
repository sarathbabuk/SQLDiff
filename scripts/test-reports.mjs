import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const require = createRequire(path.join(root, 'SQLDiff.Client/package.json'));
const ts = require('typescript');
const source = fs.readFileSync(path.join(root, 'SQLDiff.Client/src/services/reportGenerator.ts'), 'utf8');
const code = ts.transpileModule(source, { compilerOptions: { target: ts.ScriptTarget.ES2023, module: ts.ModuleKind.ESNext } }).outputText;
const report = await import('data:text/javascript;base64,' + Buffer.from(code).toString('base64'));
const meta = { sourceServer: 'source', sourceDatabase: 'SourceDb', targetServer: 'target', targetDatabase: 'TargetDb', generatedAt: 'test' };
const item = name => ({ name, type: 'Table', status: 'Different', riskLevel: 'High', riskReasons: ['Needs review'] });
for (const name of ['=HYPERLINK("https://example.invalid")', '+1+1', '-1+1', '@SUM(1)', '\t=1', '  =1']) {
  assert.ok(report.generateCsvReport([item(name)]).includes('"\'' + name.replaceAll('"', '""') + '"'), 'CSV must neutralize formula prefixes');
}
const malicious = '<img src=x onerror=alert(1)>';
assert.ok(!report.generateHtmlReport(meta, [item(malicious)]).includes(malicious));
assert.ok(report.generateHtmlReport(meta, [item(malicious)]).includes('&lt;img'));
assert.equal(JSON.parse(report.generateJsonReport(meta, [item('a,"b\nc')])).diffItems[0].name, 'a,"b\nc');
assert.ok(report.generateCsvReport([item('a,"b\nc')]).includes('"a,""b\nc"'));
console.log('Report security checks passed: HTML escaping, CSV formula neutralization/quoting, JSON round trip.');
