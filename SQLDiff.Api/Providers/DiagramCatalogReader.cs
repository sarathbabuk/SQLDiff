using System.Data.Common;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;
using static SQLDiff.Api.Providers.ProviderIds;

namespace SQLDiff.Api.Providers;

/// <summary>Read visible tables, columns and keys only. Deployment discovery keeps its stricter, independent checks.</summary>
public static class DiagramCatalogReader
{
    private static async Task<List<Dictionary<string, object?>>> Read(DbConnection connection, string sql, DiagramReadStage stage, CancellationToken token)
    {
        try { return await connection.RowsAsync(sql, token); }
        catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested)) { throw new DiagramReadException(stage, ex); }
    }
    public static async Task<DbCatalog> ReadAsync(IDatabaseProvider provider, ConnectionConfig config, CancellationToken token)
    {
        await using var connection = provider.CreateConnection(config);
        try { await connection.OpenAsync(token); }
        catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested)) { throw new DiagramReadException(DiagramReadStage.Connection, ex); }
        return await ReadOpenConnectionAsync(provider.Id, connection, token);
    }
    public static async Task<DbCatalog> ReadOpenConnectionAsync(string id, DbConnection connection, CancellationToken token)
    {
        ProviderIds.Validate(id);
        string infoSql = id == SqlServer ? "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS version,DB_NAME() AS database_name" :
            id == PostgreSql ? "SELECT version() AS version,current_database() AS database_name" : "SELECT VERSION() AS version,DATABASE() AS database_name";
        var info = (await Read(connection, infoSql, DiagramReadStage.DatabaseInfo, token)).Single();
        bool maria = info.S("version").Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
        if ((id == MySql && maria) || (id == MariaDb && !maria)) throw new DiagramReadException(DiagramReadStage.DatabaseInfo, new DiagramProviderMismatchException(maria ? MariaDb : MySql));
        var catalog = new DbCatalog { Provider = id, Version = info.S("version"), Database = info.S("database_name") };
        if (id == SqlServer)
        {
            var visibility = await Read(connection, "SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION') AS allowed", DiagramReadStage.DatabaseInfo, token);
            if (!visibility[0].B("allowed")) catalog.Unsupported.Add("Showing objects visible to this account. Database-wide VIEW DEFINITION is not required for a diagram, but inaccessible tables or relationships may be absent.");
        }
        else catalog.Unsupported.Add("Showing schema metadata visible to this connection. Inaccessible tables or relationships are not included.");
        string tableSql = id == SqlServer ? "SELECT s.name AS schema_name,t.name AS table_name FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name" :
            id == PostgreSql ? "SELECT schemaname AS schema_name,tablename AS table_name FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema') AND schemaname NOT LIKE 'pg_toast%' ORDER BY schemaname,tablename" :
            "SELECT TABLE_SCHEMA AS schema_name,TABLE_NAME AS table_name FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_TYPE='BASE TABLE' ORDER BY TABLE_SCHEMA,TABLE_NAME";
        foreach (var r in await Read(connection, tableSql, DiagramReadStage.Tables, token)) catalog.Tables.Add(new() { Schema = r.S("schema_name"), Name = r.S("table_name") });
        var tables = catalog.Tables.ToDictionary(t => (t.Schema, t.Name));
        string columns = id switch
        {
            SqlServer => """
                SELECT s.name AS schema_name,t.name AS table_name,c.name AS column_name,c.column_id AS ordinal,c.is_nullable AS nullable,
                  ty.name + CASE WHEN ty.name IN ('varchar','nvarchar','char','nchar','varbinary','binary') THEN '(' + CASE WHEN c.max_length=-1 THEN 'max' ELSE CAST(CASE WHEN ty.name IN ('nvarchar','nchar') THEN c.max_length/2 ELSE c.max_length END AS varchar(10)) END + ')' WHEN ty.name IN ('decimal','numeric') THEN '('+CAST(c.precision AS varchar(10))+','+CAST(c.scale AS varchar(10))+')' WHEN ty.name IN ('datetime2','datetimeoffset','time') THEN '('+CAST(c.scale AS varchar(10))+')' ELSE '' END AS native_type
                FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id JOIN sys.types ty ON ty.user_type_id=c.user_type_id
                WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name,c.column_id
                """,
            PostgreSql => """
                SELECT n.nspname AS schema_name,t.relname AS table_name,a.attname AS column_name,a.attnum AS ordinal,NOT a.attnotnull AS nullable,format_type(a.atttypid,a.atttypmod) AS native_type
                FROM pg_class t JOIN pg_namespace n ON n.oid=t.relnamespace JOIN pg_attribute a ON a.attrelid=t.oid
                WHERE t.relkind IN ('r','p') AND a.attnum>0 AND NOT a.attisdropped AND n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname NOT LIKE 'pg_toast%' ORDER BY n.nspname,t.relname,a.attnum
                """,
            _ => "SELECT TABLE_SCHEMA AS schema_name,TABLE_NAME AS table_name,COLUMN_NAME AS column_name,ORDINAL_POSITION AS ordinal,IS_NULLABLE='YES' AS nullable,COLUMN_TYPE AS native_type FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() ORDER BY TABLE_SCHEMA,TABLE_NAME,ORDINAL_POSITION"
        };
        foreach (var r in await Read(connection, columns, DiagramReadStage.Columns, token))
            if (tables.TryGetValue((r.S("schema_name"), r.S("table_name")), out var table)) table.Columns.Add(new(r.S("column_name"), r.S("native_type"), "", r.B("nullable"), r.N("ordinal") ?? 0));
        string pkSql = id == SqlServer ? "SELECT s.name AS schema_name,t.name AS table_name,c.name AS column_name FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1 JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=ic.column_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name,ic.key_ordinal" :
            id == PostgreSql ? "SELECT n.nspname AS schema_name,t.relname AS table_name,a.attname AS column_name FROM pg_constraint c JOIN pg_class t ON t.oid=c.conrelid JOIN pg_namespace n ON n.oid=t.relnamespace CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY k(attnum,ordinal) JOIN pg_attribute a ON a.attrelid=t.oid AND a.attnum=k.attnum WHERE c.contype='p' ORDER BY n.nspname,t.relname,k.ordinal" :
            "SELECT TABLE_SCHEMA AS schema_name,TABLE_NAME AS table_name,COLUMN_NAME AS column_name FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA=DATABASE() AND CONSTRAINT_NAME='PRIMARY' ORDER BY TABLE_SCHEMA,TABLE_NAME,ORDINAL_POSITION";
        foreach (var r in await Read(connection, pkSql, DiagramReadStage.PrimaryKeys, token))
            if (tables.TryGetValue((r.S("schema_name"), r.S("table_name")), out var table)) table.PrimaryKey.Add(r.S("column_name"));
        foreach (var group in (await Read(connection, CatalogReader.ForeignKeyQuery(id), DiagramReadStage.ForeignKeys, token)).GroupBy(r => (r.S("schema_name"), r.S("table_name"), r.S("name"))))
        {
            if (!tables.TryGetValue((group.Key.Item1, group.Key.Item2), out var table)) { catalog.Unsupported.Add("Some relationship metadata changed during discovery. Refresh after schema changes finish."); continue; }
            table.ForeignKeys.Add(new(group.Key.Item3, group.Select(r => r.S("column_name")).ToArray(), group.First().S("ref_schema"), group.First().S("ref_table"), group.Select(r => r.S("ref_column")).ToArray(), group.First().S("update_rule"), group.First().S("delete_rule")));
        }
        return catalog;
    }
}
