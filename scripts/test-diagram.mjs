import assert from 'node:assert/strict';
import { test } from 'node:test';
import { layoutDiagram, relationshipPath, filterDiagramTables, diagramGeometry } from '../SQLDiff.Client/src/services/schemaDiagram.ts';

const column = (name, pk = false, fk = false) => ({ name, dataType: 'int', nullable: false, isPrimaryKey: pk, isForeignKey: fk });
const table = (id, columns = [column('Id', true), column('ParentId', false, true)]) => ({ id, schema: 'dbo', name: id, columns });
const edge = (id, source, target) => ({ id, name: id, sourceTableId: source, targetTableId: target, sourceColumns: ['ParentId'], targetColumns: ['Id'], targetSchema: 'dbo', targetTable: target, updateRule: 'NO ACTION', deleteRule: 'NO ACTION' });
const data = tables => ({ provider: 'SqlServer', database: 'fixture', databaseVersion: 'test', generatedAt: '', tables, relationships: [], warnings: [] });

test('dependency layers put referenced tables before children', () => {
  const graph = layoutDiagram([table('Child'), table('Parent')], [edge('fk', 'Child', 'Parent')]);
  assert.ok(graph.nodes.find(n => n.table.id === 'Parent').x < graph.nodes.find(n => n.table.id === 'Child').x);
  assert.ok(relationshipPath(edge('fk', 'Child', 'Parent'), graph.nodes)?.startsWith('M '));
});
test('cyclic and self references remain finite and do not overlap table cards', () => {
  const graph = layoutDiagram([table('A'), table('B')], [edge('a', 'A', 'B'), edge('b', 'B', 'A'), edge('self', 'A', 'A')]);
  assert.equal(graph.nodes.length, 2); assert.ok(Number.isFinite(graph.width) && Number.isFinite(graph.height));
  const [a, b] = graph.nodes; assert.ok(a.x !== b.x || b.y >= a.y + a.height);
  assert.ok(relationshipPath(edge('self', 'A', 'A'), graph.nodes));
});
test('unknown targets and missing columns never create fake connections', () => {
  const graph = layoutDiagram([table('A')], []);
  assert.equal(relationshipPath(edge('gone', 'A', 'missing'), graph.nodes), null);
  assert.equal(relationshipPath({ ...edge('bad', 'A', 'A'), sourceColumns: ['missing'] }, graph.nodes), null);
});
test('key-only cards retain all relationship endpoints', () => {
  const graph = layoutDiagram([table('A', [column('Id', true), column('Detail'), column('ParentId', false, true)])], [], true);
  assert.deepEqual(graph.nodes[0].columns.map(c => c.name), ['Id', 'ParentId']);
  assert.equal(graph.nodes[0].height, diagramGeometry.header + 2 * diagramGeometry.row + diagramGeometry.bottom);
});
test('schema/search filtering and one-hop neighborhoods are explicit', () => {
  const graph = data([table('A'), table('B'), { ...table('C'), schema: 'archive' }, table('D')]);
  graph.relationships = [edge('ab', 'B', 'A'), edge('bc', 'C', 'B')];
  assert.deepEqual(filterDiagramTables(graph, '', '', 'A').map(t => t.id), ['A', 'B']);
  assert.deepEqual(filterDiagramTables(graph, 'ARCHIVE.c', '').map(t => t.id), ['C']);
  assert.deepEqual(filterDiagramTables(graph, '', 'dbo').map(t => t.id), ['A', 'B', 'D']);
});
test('empty and disconnected schemas produce bounded deterministic layouts', () => {
  assert.equal(layoutDiagram([], []).nodes.length, 0);
  const tables = [table('B'), table('A')]; assert.deepEqual(layoutDiagram(tables, []), layoutDiagram([...tables].reverse(), []));
});
