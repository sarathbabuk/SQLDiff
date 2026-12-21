using System.Text.Json;
using SQLDiff.Api.Models;
using SQLDiff.Api.Providers;

namespace SQLDiff.Api.Services;

public sealed record DiagramColumn(string Name, string DataType, bool Nullable, bool IsPrimaryKey, bool IsForeignKey);
public sealed record DiagramTable(string Id, string Schema, string Name, DiagramColumn[] Columns);
public sealed record DiagramRelationship(string Id, string Name, string SourceTableId, string? TargetTableId,
    string[] SourceColumns, string TargetSchema, string TargetTable, string[] TargetColumns, string UpdateRule, string DeleteRule);
public sealed record SchemaDiagram(string Provider, string Database, string DatabaseVersion, DateTimeOffset GeneratedAt,
    DiagramTable[] Tables, DiagramRelationship[] Relationships, string[] Warnings);

public sealed class SchemaDiagramService(ProviderRegistry providers)
{
    public async Task<SchemaDiagram> ReadAsync(ConnectionConfig config, CancellationToken token)
    {
        ConnectionConfig resolved; IDatabaseProvider provider;
        try { resolved = providers.Resolve(config); provider = providers.Get(resolved.Provider); }
        catch (Exception ex) { throw new DiagramReadException(DiagramReadStage.Configuration, ex); }
        return Build(await DiagramCatalogReader.ReadAsync(provider, resolved, token));
    }

    private static string TableId(string schema, string name) => "table_" + DacComparisonEngine.Hash(JsonSerializer.Serialize(new[] { schema, name }));

    public static SchemaDiagram Build(DbCatalog catalog)
    {
        var warnings = new List<string>(catalog.Unsupported);
        var tables = catalog.Tables.OrderBy(t => t.Schema, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal).ToArray();
        var byName = tables.ToDictionary(t => (t.Schema, t.Name));
        var nodes = tables.Select(t => new DiagramTable(TableId(t.Schema, t.Name), t.Schema, t.Name,
            t.Columns.OrderBy(c => c.Ordinal).Select(c => new DiagramColumn(c.Name, c.NativeType, c.Nullable,
                t.PrimaryKey.Contains(c.Name, StringComparer.Ordinal), t.ForeignKeys.Any(f => f.Columns.Contains(c.Name, StringComparer.Ordinal)))).ToArray())).ToArray();
        var edges = new List<DiagramRelationship>();
        foreach (var table in tables)
        {
            foreach (var fk in table.ForeignKeys.OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                if (fk.Columns.Length == 0 || fk.Columns.Length != fk.ReferencedColumns.Length || fk.Columns.Any(c => !table.Columns.Any(column => column.Name == c)))
                { warnings.Add($"Relationship {table.Schema}.{table.Name}.{fk.Name} has incomplete column metadata. Refresh after schema changes finish."); continue; }
                byName.TryGetValue((fk.ReferencedSchema, fk.ReferencedTable), out var target);
                if (target != null && fk.ReferencedColumns.Any(c => !target.Columns.Any(column => column.Name == c)))
                { warnings.Add($"Relationship {table.Schema}.{table.Name}.{fk.Name} has incomplete referenced-column metadata. Refresh after schema changes finish."); continue; }
                if (target == null) warnings.Add($"Referenced table {fk.ReferencedSchema}.{fk.ReferencedTable} is outside the visible catalog. Its relationship is listed but cannot be drawn.");
                edges.Add(new("fk_" + DacComparisonEngine.Hash(JsonSerializer.Serialize(new[] { table.Schema, table.Name, fk.Name })),
                    fk.Name, TableId(table.Schema, table.Name), target == null ? null : TableId(target.Schema, target.Name),
                    fk.Columns, fk.ReferencedSchema, fk.ReferencedTable, fk.ReferencedColumns, fk.UpdateRule, fk.DeleteRule));
            }
        }
        return new(catalog.Provider, catalog.Database, catalog.Version, DateTimeOffset.UtcNow, nodes, edges.ToArray(), warnings.Distinct(StringComparer.Ordinal).ToArray());
    }
}
