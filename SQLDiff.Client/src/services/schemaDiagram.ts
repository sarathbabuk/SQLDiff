export interface DiagramColumn { name: string; dataType: string; nullable: boolean; isPrimaryKey: boolean; isForeignKey: boolean }
export interface DiagramTable { id: string; schema: string; name: string; columns: DiagramColumn[] }
export interface DiagramRelationship {
  id: string; name: string; sourceTableId: string; targetTableId: string | null;
  sourceColumns: string[]; targetSchema: string; targetTable: string; targetColumns: string[];
  updateRule: string; deleteRule: string;
}
export interface SchemaDiagramData {
  provider: string; database: string; databaseVersion: string; generatedAt: string;
  tables: DiagramTable[]; relationships: DiagramRelationship[]; warnings: string[];
}
export const diagramGeometry = { width: 360, header: 46, row: 24, bottom: 10, horizontalGap: 180, verticalGap: 64 };
export interface DiagramNode { table: DiagramTable; columns: DiagramColumn[]; x: number; y: number; height: number }
export interface DiagramLayout { nodes: DiagramNode[]; width: number; height: number }

/** Condense cycles before assigning dependency layers, so self/cyclic FKs cannot hang layout. */
export function layoutDiagram(tables: DiagramTable[], relationships: DiagramRelationship[], keysOnly = false): DiagramLayout {
  const sorted = [...tables].sort((a, b) => `${a.schema}.${a.name}`.localeCompare(`${b.schema}.${b.name}`, 'en') || a.id.localeCompare(b.id));
  if (!sorted.length) return { nodes: [], width: 800, height: 400 };
  const byId = new Map(sorted.map(t => [t.id, t]));
  const children = new Map(sorted.map(t => [t.id, new Set<string>()]));
  for (const edge of relationships) if (edge.targetTableId && byId.has(edge.sourceTableId) && byId.has(edge.targetTableId)) children.get(edge.targetTableId)!.add(edge.sourceTableId);
  let counter = 0;
  const indexes = new Map<string, number>(), low = new Map<string, number>(), stack: string[] = [], onStack = new Set<string>(), groups: string[][] = [];
  function visit(id: string) {
    indexes.set(id, counter); low.set(id, counter++); stack.push(id); onStack.add(id);
    for (const child of children.get(id)!) {
      if (!indexes.has(child)) { visit(child); low.set(id, Math.min(low.get(id)!, low.get(child)!)); }
      else if (onStack.has(child)) low.set(id, Math.min(low.get(id)!, indexes.get(child)!));
    }
    if (low.get(id) === indexes.get(id)) {
      const group: string[] = []; let child: string;
      do { child = stack.pop()!; onStack.delete(child); group.push(child); } while (child !== id);
      groups.push(group);
    }
  }
  for (const table of sorted) if (!indexes.has(table.id)) visit(table.id);
  const groupOf = new Map<string, number>(); groups.forEach((group, i) => group.forEach(id => groupOf.set(id, i)));
  const outgoing = groups.map(() => new Set<number>()), indegree = groups.map(() => 0), ranks = groups.map(() => 0);
  for (const [parent, links] of children) for (const child of links) {
    const a = groupOf.get(parent)!, b = groupOf.get(child)!;
    if (a !== b && !outgoing[a].has(b)) { outgoing[a].add(b); indegree[b]++; }
  }
  const queue = indegree.map((count, i) => count === 0 ? i : -1).filter(i => i >= 0);
  for (let i = 0; i < queue.length; i++) for (const child of outgoing[queue[i]]) {
    ranks[child] = Math.max(ranks[child], ranks[queue[i]] + 1);
    if (--indegree[child] === 0) queue.push(child);
  }
  const bottoms = new Map<number, number>();
  const nodes = sorted.map(table => {
    const rank = ranks[groupOf.get(table.id)!];
    const columns = keysOnly ? table.columns.filter(c => c.isPrimaryKey || c.isForeignKey) : table.columns;
    const height = diagramGeometry.header + Math.max(1, columns.length) * diagramGeometry.row + diagramGeometry.bottom;
    const y = bottoms.get(rank) ?? 80; bottoms.set(rank, y + height + diagramGeometry.verticalGap);
    return { table, columns, x: 48 + rank * (diagramGeometry.width + diagramGeometry.horizontalGap), y, height };
  });
  return { nodes, width: Math.max(...nodes.map(n => n.x + diagramGeometry.width)) + 160, height: Math.max(...nodes.map(n => n.y + n.height)) + 48 };
}

export function relationshipPath(edge: DiagramRelationship, nodes: DiagramNode[], lane = 0): string | null {
  const source = nodes.find(n => n.table.id === edge.sourceTableId), target = nodes.find(n => n.table.id === edge.targetTableId);
  if (!source || !target) return null;
  const sourceRow = source.columns.findIndex(c => c.name === edge.sourceColumns[0]), targetRow = target.columns.findIndex(c => c.name === edge.targetColumns[0]);
  if (sourceRow < 0 || targetRow < 0) return null;
  const sy = source.y + diagramGeometry.header + (sourceRow + 0.5) * diagramGeometry.row;
  const ty = target.y + diagramGeometry.header + (targetRow + 0.5) * diagramGeometry.row;
  const offset = 54 + lane % 4 * 14;
  if (source.x === target.x) {
    const x = source.x + diagramGeometry.width, outside = x + offset;
    return source === target && sourceRow === targetRow
      ? `M ${x} ${sy} C ${outside} ${sy - 45}, ${outside} ${ty + 45}, ${x} ${ty}`
      : `M ${x} ${sy} C ${outside} ${sy}, ${outside} ${ty}, ${x} ${ty}`;
  }
  const sx = source.x > target.x ? source.x : source.x + diagramGeometry.width;
  const tx = source.x > target.x ? target.x + diagramGeometry.width : target.x;
  const middle = (sx + tx) / 2 + lane % 3 * 10;
  return `M ${sx} ${sy} C ${middle} ${sy}, ${middle} ${ty}, ${tx} ${ty}`;
}

export function filterDiagramTables(data: SchemaDiagramData, search: string, schema: string, focusId?: string): DiagramTable[] {
  const related = new Set([focusId]);
  if (focusId) for (const edge of data.relationships) {
    if (edge.sourceTableId === focusId && edge.targetTableId) related.add(edge.targetTableId);
    if (edge.targetTableId === focusId) related.add(edge.sourceTableId);
  }
  const query = search.trim().toLocaleLowerCase();
  return data.tables.filter(t => (!schema || t.schema === schema) && (!query || `${t.schema}.${t.name}`.toLocaleLowerCase().includes(query)) && (!focusId || related.has(t.id)));
}
