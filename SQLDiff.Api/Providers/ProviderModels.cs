using System.Data.Common;
using System.Text.Json;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Providers;

public static class ProviderIds
{
    public const string SqlServer = "SqlServer", PostgreSql = "PostgreSql", MySql = "MySql", MariaDb = "MariaDb";
    public static readonly string[] All = [SqlServer, PostgreSql, MySql, MariaDb];
    public static void Validate(string id) { if (!All.Contains(id, StringComparer.Ordinal)) throw new InvalidOperationException("Unknown database provider."); }
}

public sealed record DbColumn(string Name, string NativeType, string DataType, bool Nullable, int Ordinal,
    long? Length = null, int? Precision = null, int? Scale = null, string? Default = null,
    bool Identity = false, string? Generated = null, string? Collation = null, string? IdentitySeed = null, string? IdentityIncrement = null, string? DefaultConstraintName = null);
public sealed record DbConstraint(string Name, string Kind, string Definition);
public sealed record DbIndex(string Name, string Definition, bool Unique);
public sealed record DbForeignKey(string Name, string[] Columns, string ReferencedSchema, string ReferencedTable, string[] ReferencedColumns, string UpdateRule, string DeleteRule);
public sealed class DbTable
{
    public string Schema { get; set; } = "";
    public string Name { get; set; } = "";
    public string Key => Schema + "." + Name;
    public List<DbColumn> Columns { get; set; } = [];
    public List<string> PrimaryKey { get; set; } = [];
    public string? PrimaryKeyName { get; set; }
    public List<DbConstraint> Constraints { get; set; } = [];
    public List<DbIndex> Indexes { get; set; } = [];
    public List<DbForeignKey> ForeignKeys { get; set; } = [];
    public List<string> Unsupported { get; set; } = [];
    public string CreateSql { get; set; } = "";
    public string? StorageEngine { get; set; }
}
public sealed record DbCodeObject(string Schema, string Name, string Kind, string Definition);
public sealed class DbCatalog
{
    public string Provider { get; set; } = "";
    public string Version { get; set; } = "";
    public string Database { get; set; } = "";
    public string Collation { get; set; } = "";
    public string InstanceIdentity { get; set; } = "";
    public bool LimitedMetadata { get; set; }
    public SortedDictionary<string, string> ExecutionSettings { get; set; } = new(StringComparer.Ordinal);
    public List<DbTable> Tables { get; set; } = [];
    public List<DbCodeObject> CodeObjects { get; set; } = [];
    public List<string> Unsupported { get; set; } = [];
    public string Fingerprint => DacComparisonEngine.Hash(JsonSerializer.Serialize(new {
        Provider, Version, Database, Collation, InstanceIdentity, LimitedMetadata, ExecutionSettings, Tables = Tables.OrderBy(t => t.Key, StringComparer.Ordinal),
        CodeObjects = CodeObjects.OrderBy(t => t.Schema + "." + t.Name, StringComparer.Ordinal), Unsupported }));
}
public interface IDatabaseProvider
{
    string Id { get; }
    bool TransactionalDdl { get; }
    string Quote(string name);
    DbConnection CreateConnection(ConnectionConfig config);
    Task<DbCatalog> DiscoverAsync(ConnectionConfig config, CancellationToken token);
    Task<IReadOnlyList<string>> DatabasesAsync(ConnectionConfig config, CancellationToken token);
}

public static class DbCommands
{
    public static DbCommand Command(this DbConnection connection, string sql, DbTransaction? transaction = null, params (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand(); command.CommandText = sql; command.CommandTimeout = 120; command.Transaction = transaction;
        foreach (var (name, value) in values) { var p = command.CreateParameter(); p.ParameterName = name; p.Value = value ?? DBNull.Value; command.Parameters.Add(p); }
        return command;
    }
    public static async Task<List<Dictionary<string, object?>>> RowsAsync(this DbConnection connection, string sql, CancellationToken token,
        DbTransaction? transaction = null, params (string Name, object? Value)[] values)
    {
        await using var command = connection.Command(sql, transaction, values);
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(token)) { var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase); for (int i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i); rows.Add(row); }
        return rows;
    }
    public static string S(this Dictionary<string, object?> row, string name) => row.GetValueOrDefault(name)?.ToString() ?? "";
    public static int? N(this Dictionary<string, object?> row, string name) => row.GetValueOrDefault(name) is { } v ? Convert.ToInt32(v) : null;
    public static long? L(this Dictionary<string, object?> row, string name) => row.GetValueOrDefault(name) is { } v ? Convert.ToInt64(v) : null;
    public static bool B(this Dictionary<string, object?> row, string name) => row.GetValueOrDefault(name) is { } v && Convert.ToBoolean(v);
    public static string Qualified(this IDatabaseProvider provider, DbTable table) => provider.Quote(table.Schema) + "." + provider.Quote(table.Name);
}
