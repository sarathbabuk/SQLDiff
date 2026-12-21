using Microsoft.Data.SqlClient;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services;

public static class PreflightService
{
    private static string Q(string name) => DefaultConstraintScripts.Quote(name);
    private static string Name(TableSchema table) => Q(table.SchemaName) + "." + Q(table.TableName);

    public static PreflightResult Run(PreflightRequest request)
    {
        var source = SchemaReader.ReadSchema(request.Source);
        var target = SchemaReader.ReadSchema(request.Target);
        using var connection = new SqlConnection(request.Target.ToConnectionString());
        connection.Open();
        return Analyze(source, target, request.SelectedItemIds, request.ComparisonFingerprint, query =>
        {
            using var command = new SqlCommand(query, connection) { CommandTimeout = 30 };
            return Convert.ToInt64(command.ExecuteScalar());
        });
    }


    public static PreflightResult RunForPlan(ConnectionConfig sourceConfig, ConnectionConfig targetConfig, List<DiffItem> planned, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var source = SchemaReader.ReadSchema(sourceConfig);
        var target = SchemaReader.ReadSchema(targetConfig);
        var legacy = SchemaComparer.Compare(source, target);
        var names = planned.Where(i => i.Type == "Table").Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = legacy.DiffItems.Where(i => i.Type == "Table" && names.Contains(i.Name) && i.Status != DiffStatus.Identical).Select(i => i.Id).ToList();
        if (selected.Count == 0) return new() { Issues = [new() { ObjectName = "DacFx", Message = "No applicable existing-column data checks. The deployment engine will validate constraints and schema changes." }] };
        using var connection = new SqlConnection(targetConfig.ToConnectionString());
        connection.OpenAsync(cancellation).GetAwaiter().GetResult();
        return Analyze(source, target, selected, legacy.Fingerprint, sql =>
        {
            using var command = new SqlCommand(sql, connection) { CommandTimeout = 30 };
            return Convert.ToInt64(command.ExecuteScalarAsync(cancellation).GetAwaiter().GetResult());
        });
    }

    // The delegate keeps planning testable without running migrations or requiring a database.
    public static PreflightResult Analyze(DatabaseSchema source, DatabaseSchema target,
        List<string> selectedIds, string expectedFingerprint, Func<string, long> count)
    {
        var comparison = SchemaComparer.Compare(source, target);
        var result = new PreflightResult { Fingerprint = comparison.Fingerprint };
        void Issue(string name, string severity, string message, long? rows = null) => result.Issues.Add(new()
            { ObjectName = name, Severity = severity, Message = message, AffectedRows = rows });
        if (string.IsNullOrWhiteSpace(expectedFingerprint) || expectedFingerprint != comparison.Fingerprint)
        {
            Issue("Database", "Blocker", "Source or target schema changed since comparison. Compare again and regenerate the script.");
            return result;
        }
        var selected = comparison.DiffItems.Where(i => selectedIds.Contains(i.Id) && i.Status != DiffStatus.Identical).ToList();
        if (selected.Count == 0 || selectedIds.Distinct().Count() != selected.Count)
        {
            Issue("Selection", "Blocker", "Select valid changed objects and regenerate the script.");
            return result;
        }
        void Check(string name, string query, string message, string severity = "Blocker")
        {
            try
            {
                long rows = count(query);
                Issue(name, rows > 0 ? severity : "Info", message, rows);
            }
            catch (Exception ex)
            {
                Issue(name, "Blocker", "Could not complete data check: " + ex.Message);
            }
        }
        foreach (var item in selected)
        {
            if (item.Type != "Table") continue;
            target.Tables.TryGetValue(item.Name, out var current);
            source.Tables.TryGetValue(item.Name, out var desired);
            if (current == null) continue; // New empty tables have no existing rows to validate.
            string table = Name(current);
            if (desired == null)
            {
                Check(item.Name, $"SELECT COUNT_BIG(*) FROM {table};", "Rows will be deleted by dropping this table.", "Warning");
                continue;
            }
            foreach (var column in desired.Columns)
            {
                var old = current.Columns.FirstOrDefault(c => c.ColumnName.Equals(column.ColumnName, StringComparison.OrdinalIgnoreCase));
                string label = item.Name + "." + Q(column.ColumnName);
                string col = Q(column.ColumnName);
                if (old == null)
                {
                    if (!column.IsNullable && !column.IsIdentity && string.IsNullOrWhiteSpace(column.DefaultValue))
                        Check(label, $"SELECT COUNT_BIG(*) FROM {table};", "Existing rows prevent adding a NOT NULL column without a default.");
                    continue;
                }
                if (old.IsNullable && !column.IsNullable)
                    Check(label, $"SELECT COUNT_BIG(*) FROM {table} WHERE {col} IS NULL;", "NULL rows prevent changing this column to NOT NULL.");
                bool stringType = new[] { "varchar", "nvarchar", "char", "nchar", "binary", "varbinary" }.Contains(column.DataType.ToLowerInvariant());
                if (stringType && column.DataType.Equals(old.DataType, StringComparison.OrdinalIgnoreCase) && column.MaxLength != -1 && (old.MaxLength == -1 || old.MaxLength > column.MaxLength))
                    Check(label, $"SELECT COUNT_BIG(*) FROM {table} WHERE DATALENGTH({col}) > {column.MaxLength};", "Values exceed the proposed column length in bytes.");
                if (column.DataType != old.DataType || column.Precision != old.Precision || column.Scale != old.Scale)
                {
                    var type = ConversionType(column);
                    if (type == null) Issue(label, "Warning", "Conversion checks are unavailable for this data type; review the migration manually.");
                    else Check(label, $"SELECT COUNT_BIG(*) FROM {table} WHERE {col} IS NOT NULL AND TRY_CONVERT({type}, {col}) IS NULL;", "Values cannot convert to the proposed data type.");
                    Issue(label, "Warning", "Conversions may round values or change representation even when conversion succeeds.");
                }
            }
            foreach (var removed in current.Columns.Where(c => !desired.Columns.Any(d => d.ColumnName.Equals(c.ColumnName, StringComparison.OrdinalIgnoreCase))))
                Check(item.Name + "." + Q(removed.ColumnName), $"SELECT COUNT_BIG(*) FROM {table} WHERE {Q(removed.ColumnName)} IS NOT NULL;", "Non-NULL values will be deleted by dropping this column.", "Warning");
            foreach (var index in desired.Indexes.Where(i => i.IsUnique || i.IsPrimaryKey))
            {
                if (current.Indexes.Any(i => i.IndexName == index.IndexName && i.IsUnique == index.IsUnique && i.IsPrimaryKey == index.IsPrimaryKey && i.Columns.SequenceEqual(index.Columns))) continue;
                if (index.Columns.Count == 0 || index.Columns.Any(c => !current.Columns.Any(x => x.ColumnName == c)))
                {
                    Issue(item.Name, "Warning", $"Unique key {index.IndexName} includes new columns; validate their resulting values manually.");
                    continue;
                }
                string columns = string.Join(", ", index.Columns.Select(Q));
                Check(item.Name, $"SELECT COUNT_BIG(*) FROM (SELECT {columns} FROM {table} GROUP BY {columns} HAVING COUNT_BIG(*) > 1) duplicates;", $"Duplicate key groups prevent creating {index.IndexName}.");
            }
            foreach (var fk in desired.ForeignKeys)
            {
                if (current.ForeignKeys.Any(f => f.KeyName == fk.KeyName && f.ReferencedSchema == fk.ReferencedSchema && f.ReferencedTable == fk.ReferencedTable && f.LocalColumns.SequenceEqual(fk.LocalColumns) && f.ReferencedColumns.SequenceEqual(fk.ReferencedColumns))) continue;
                var referenced = target.Tables.Values.FirstOrDefault(t => t.SchemaName == fk.ReferencedSchema && t.TableName == fk.ReferencedTable);
                if (referenced == null || fk.LocalColumns.Count == 0 || fk.LocalColumns.Count != fk.ReferencedColumns.Count || fk.LocalColumns.Any(c => !current.Columns.Any(x => x.ColumnName == c)) || fk.ReferencedColumns.Any(c => !referenced.Columns.Any(x => x.ColumnName == c)))
                {
                    Issue(item.Name, "Warning", $"Foreign key {fk.KeyName} depends on new objects or columns; validate after those changes.");
                    continue;
                }
                var notNull = string.Join(" AND ", fk.LocalColumns.Select(c => $"child.{Q(c)} IS NOT NULL"));
                var joins = string.Join(" AND ", fk.LocalColumns.Zip(fk.ReferencedColumns, (c, r) => $"child.{Q(c)} = parent.{Q(r)}"));
                Check(item.Name, $"SELECT COUNT_BIG(*) FROM {table} child WHERE {notNull} AND NOT EXISTS (SELECT 1 FROM {Name(referenced)} parent WHERE {joins});", $"Orphaned rows prevent creating foreign key {fk.KeyName}.");
            }
        }
        Issue("Preflight", "Info", "Checks inspect current data for selected schema changes. They do not validate arbitrary script edits or guarantee future data remains unchanged.");
        return result;
    }

    private static string? ConversionType(ColumnSchema col)
    {
        string type = col.DataType.ToLowerInvariant();
        if (new[] { "int", "bigint", "smallint", "tinyint", "bit", "date", "datetime", "smalldatetime", "money", "smallmoney", "uniqueidentifier", "real", "float" }.Contains(type)) return type;
        if (type is "decimal" or "numeric" && col.Precision is >= 1 and <= 38 && col.Scale >= 0 && col.Scale <= col.Precision) return $"{type}({col.Precision},{col.Scale})";
        if (type is "datetime2" or "datetimeoffset" or "time" && col.Scale is >= 0 and <= 7) return $"{type}({col.Scale})";
        return null;
    }
}
