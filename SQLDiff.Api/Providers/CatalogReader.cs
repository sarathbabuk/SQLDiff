using SQLDiff.Api.Models;
using static SQLDiff.Api.Providers.ProviderIds;

namespace SQLDiff.Api.Providers;

public static class CatalogReader
{
    private const string PgForeignKeySql = """
        SELECT n.nspname AS schema_name,t.relname AS table_name,c.conname AS name,a.attname AS column_name,
          rn.nspname AS ref_schema,rt.relname AS ref_table,ra.attname AS ref_column,k.ordinal AS ordinal,
          CASE c.confupdtype WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT' WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT' END AS update_rule,
          CASE c.confdeltype WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT' WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT' END AS delete_rule
        FROM pg_constraint c JOIN pg_class t ON t.oid=c.conrelid JOIN pg_namespace n ON n.oid=t.relnamespace
        JOIN pg_class rt ON rt.oid=c.confrelid JOIN pg_namespace rn ON rn.oid=rt.relnamespace
        CROSS JOIN LATERAL unnest(c.conkey,c.confkey) WITH ORDINALITY AS k(attnum,refnum,ordinal)
        JOIN pg_attribute a ON a.attrelid=t.oid AND a.attnum=k.attnum
        JOIN pg_attribute ra ON ra.attrelid=rt.oid AND ra.attnum=k.refnum
        WHERE c.contype='f' AND n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname NOT LIKE 'pg_toast%'
        ORDER BY n.nspname,t.relname,c.conname,k.ordinal
        """;
    internal static string ForeignKeyQuery(string id) => id == SqlServer ? "SELECT s.name AS schema_name,t.name AS table_name,f.name AS name,c.name AS column_name,rs.name AS ref_schema,rt.name AS ref_table,rc.name AS ref_column,fc.constraint_column_id AS ordinal,REPLACE(f.update_referential_action_desc,'_',' ') AS update_rule,REPLACE(f.delete_referential_action_desc,'_',' ') AS delete_rule FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id JOIN sys.tables t ON t.object_id=f.parent_object_id JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=fc.parent_column_id JOIN sys.tables rt ON rt.object_id=f.referenced_object_id JOIN sys.schemas rs ON rs.schema_id=rt.schema_id JOIN sys.columns rc ON rc.object_id=rt.object_id AND rc.column_id=fc.referenced_column_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name,f.name,fc.constraint_column_id" : id == PostgreSql ? PgForeignKeySql : "SELECT k.TABLE_SCHEMA AS schema_name,k.TABLE_NAME AS table_name,k.CONSTRAINT_NAME AS name,k.COLUMN_NAME AS column_name,k.REFERENCED_TABLE_SCHEMA AS ref_schema,k.REFERENCED_TABLE_NAME AS ref_table,k.REFERENCED_COLUMN_NAME AS ref_column,k.ORDINAL_POSITION AS ordinal,r.UPDATE_RULE AS update_rule,r.DELETE_RULE AS delete_rule FROM information_schema.KEY_COLUMN_USAGE k JOIN information_schema.REFERENTIAL_CONSTRAINTS r ON r.CONSTRAINT_SCHEMA=k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME=k.CONSTRAINT_NAME AND r.TABLE_NAME=k.TABLE_NAME WHERE k.TABLE_SCHEMA=DATABASE() AND k.REFERENCED_TABLE_NAME IS NOT NULL ORDER BY k.TABLE_NAME,k.CONSTRAINT_NAME,k.ORDINAL_POSITION";

    public static async Task<DbCatalog> ReadAsync(IDatabaseProvider provider, ConnectionConfig config, CancellationToken token)
    {
        await using var connection = provider.CreateConnection(config); await connection.OpenAsync(token);
        string id = provider.Id;
        var version = await connection.RowsAsync(id == SqlServer ? "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS version, CAST(DATABASEPROPERTYEX(DB_NAME(),'Collation') AS nvarchar(128)) AS collation" : id == PostgreSql ? "SELECT version() AS version, datcollate AS collation FROM pg_database WHERE datname=current_database()" : "SELECT VERSION() AS version, @@collation_database AS collation", token);
        var catalog = new DbCatalog { Provider = id, Database = config.Database, Version = version[0].S("version"), Collation = version[0].S("collation") };
        string identitySql = id == SqlServer ? "SELECT CONCAT(CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)),':',DB_ID()) AS identity_value" : id == PostgreSql ? "SELECT concat(inet_server_addr(),':',inet_server_port(),':',oid) AS identity_value FROM pg_database WHERE datname=current_database()" : id == MySql ? "SELECT CONCAT(@@server_uuid,':',DATABASE()) AS identity_value" : "SELECT CONCAT(@@hostname,':',@@port,':',@@server_id,':',DATABASE()) AS identity_value";
        if ((id == MySql && catalog.Version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)) || (id == MariaDb && !catalog.Version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The selected provider does not match the database server. Select MySQL or MariaDB explicitly.");
        catalog.InstanceIdentity = (await connection.RowsAsync(identitySql, token)).Single().S("identity_value");
        if (id is MySql or MariaDb)
        {
            var settings = (await connection.RowsAsync("SELECT @@SESSION.sql_mode AS sql_mode,@@lower_case_table_names AS lower_case_table_names", token)).Single();
            catalog.ExecutionSettings["sql_mode"] = string.Join(",", settings.S("sql_mode").Split(',').Order(StringComparer.Ordinal));
            catalog.ExecutionSettings["lower_case_table_names"] = settings.S("lower_case_table_names");
        }
        else if (id == PostgreSql)
        {
            var settings = (await connection.RowsAsync("SELECT current_setting('standard_conforming_strings') AS strings,current_setting('client_encoding') AS encoding", token)).Single();
            catalog.ExecutionSettings["standard_conforming_strings"] = settings.S("strings"); catalog.ExecutionSettings["client_encoding"] = settings.S("encoding");
        }
        if (id == SqlServer)
        {
            var permission = await connection.RowsAsync("SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION') AS allowed", token);
            catalog.LimitedMetadata = !permission[0].B("allowed");
        }
        else if (id is MySql or MariaDb)
        {
            var grants = (await connection.RowsAsync("SHOW GRANTS FOR CURRENT_USER", token)).SelectMany(r => r.Values).Select(v => v?.ToString() ?? "").ToArray();
            if (!MetadataPrivileges.HasCompleteMySqlMetadata(grants, config.Database, id == MariaDb)) catalog.Unsupported.Add("Complete metadata visibility could not be proven from direct grants. Require database SELECT, SHOW VIEW and TRIGGER plus global SHOW_ROUTINE (MySQL) or global SELECT for routine definitions. Role-only and partial-revoke configurations require qualification.");
        }
        string tableSql = id == SqlServer ? "SELECT s.name AS schema_name,t.name AS table_name FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name" :
            id == PostgreSql ? "SELECT schemaname AS schema_name,tablename AS table_name FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema') AND schemaname NOT LIKE 'pg_toast%' ORDER BY schemaname,tablename" :
            "SELECT TABLE_SCHEMA AS schema_name,TABLE_NAME AS table_name,ENGINE AS engine FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_TYPE='BASE TABLE' ORDER BY TABLE_SCHEMA,TABLE_NAME";
        foreach (var row in await connection.RowsAsync(tableSql, token)) catalog.Tables.Add(new() { Schema = row.S("schema_name"), Name = row.S("table_name"), StorageEngine = row.S("engine") });
        string columnSql = id switch
        {
            SqlServer => """
                SELECT s.name AS schema_name,t.name AS table_name,c.name AS column_name,ty.name AS data_type,
                  ty.name + CASE WHEN ty.name IN ('varchar','nvarchar','char','nchar','varbinary','binary') THEN '(' + CASE WHEN c.max_length=-1 THEN 'max' ELSE CAST(CASE WHEN ty.name IN ('nvarchar','nchar') THEN c.max_length/2 ELSE c.max_length END AS varchar(10)) END + ')' WHEN ty.name IN ('decimal','numeric') THEN '(' + CAST(c.precision AS varchar(10))+','+CAST(c.scale AS varchar(10))+')' WHEN ty.name IN ('datetime2','datetimeoffset','time') THEN '('+CAST(c.scale AS varchar(10))+')' ELSE '' END AS native_type,
                  CASE WHEN ty.name IN ('nvarchar','nchar') AND c.max_length>0 THEN c.max_length/2 ELSE c.max_length END AS length,
                  CAST(c.precision AS int) AS precision, CAST(c.scale AS int) AS scale,c.column_id AS ordinal,c.is_nullable AS nullable,c.is_identity AS identity_column,
                  cc.definition AS generated,dc.definition AS default_value,c.collation_name AS collation_name,
                  ty.is_user_defined AS custom_type,c.is_sparse AS sparse,c.generated_always_type AS generated_always,
                  CONVERT(varchar(50),ic.seed_value) AS identity_seed,CONVERT(varchar(50),ic.increment_value) AS identity_increment,dc.name AS default_constraint_name
                FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id JOIN sys.types ty ON c.user_type_id=ty.user_type_id
                LEFT JOIN sys.computed_columns cc ON cc.object_id=c.object_id AND cc.column_id=c.column_id
                LEFT JOIN sys.identity_columns ic ON ic.object_id=c.object_id AND ic.column_id=c.column_id
                LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name,c.column_id
                """,
            PostgreSql => """
                SELECT n.nspname AS schema_name,t.relname AS table_name,a.attname AS column_name,ty.typname AS data_type,
                  format_type(a.atttypid,a.atttypmod) AS native_type,a.attnum AS ordinal,NOT a.attnotnull AS nullable,
                  a.attidentity<>'' AS identity_column,CASE WHEN a.attgenerated<>'' THEN pg_get_expr(d.adbin,d.adrelid) END AS generated,
                  CASE WHEN a.attgenerated='' THEN pg_get_expr(d.adbin,d.adrelid) END AS default_value,coll.collname AS collation_name,
                  ty.typtype NOT IN ('b') AS custom_type
                FROM pg_class t JOIN pg_namespace n ON n.oid=t.relnamespace JOIN pg_attribute a ON a.attrelid=t.oid
                JOIN pg_type ty ON ty.oid=a.atttypid LEFT JOIN pg_attrdef d ON d.adrelid=t.oid AND d.adnum=a.attnum LEFT JOIN pg_collation coll ON coll.oid=a.attcollation
                WHERE t.relkind IN ('r','p') AND a.attnum>0 AND NOT a.attisdropped AND n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname NOT LIKE 'pg_toast%' ORDER BY n.nspname,t.relname,a.attnum
                """,
            _ => """
                SELECT TABLE_SCHEMA AS schema_name,TABLE_NAME AS table_name,COLUMN_NAME AS column_name,DATA_TYPE AS data_type,COLUMN_TYPE AS native_type,
                  CHARACTER_MAXIMUM_LENGTH AS length,NUMERIC_PRECISION AS precision,COALESCE(NUMERIC_SCALE,DATETIME_PRECISION) AS scale,ORDINAL_POSITION AS ordinal,
                  IS_NULLABLE='YES' AS nullable,EXTRA LIKE '%auto_increment%' AS identity_column,NULLIF(GENERATION_EXPRESSION,'') AS generated,
                  COLUMN_DEFAULT AS default_value,COLLATION_NAME AS collation_name,EXTRA AS extra
                FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() ORDER BY TABLE_SCHEMA,TABLE_NAME,ORDINAL_POSITION
                """
        };
        foreach (var row in await connection.RowsAsync(columnSql, token))
        {
            var table = catalog.Tables.SingleOrDefault(t => t.Schema == row.S("schema_name") && t.Name == row.S("table_name")); if (table == null) continue;
            table.Columns.Add(new(row.S("column_name"), row.S("native_type"), row.S("data_type"), row.B("nullable"), row.N("ordinal") ?? 0,
                row.L("length"), row.N("precision"), row.N("scale"), row.GetValueOrDefault("default_value")?.ToString(), row.B("identity_column"), row.GetValueOrDefault("generated")?.ToString(), row.GetValueOrDefault("collation_name")?.ToString(), row.GetValueOrDefault("identity_seed")?.ToString(), row.GetValueOrDefault("identity_increment")?.ToString(), row.GetValueOrDefault("default_constraint_name")?.ToString()));
            if (row.B("custom_type") || row.B("sparse") || row.N("generated_always") is > 0) table.Unsupported.Add("Special column: " + row.S("column_name"));
            if (row.S("extra").Contains("INVISIBLE", StringComparison.OrdinalIgnoreCase)) table.Unsupported.Add("Invisible column: " + row.S("column_name"));
        }
        string pkSql = id == SqlServer ? "SELECT s.name AS schema_name,t.name AS table_name,i.name AS pk_name,c.name AS column_name,ic.key_ordinal AS ordinal FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1 JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=ic.column_id ORDER BY s.name,t.name,ic.key_ordinal" :
            id == PostgreSql ? "SELECT n.nspname AS schema_name,t.relname AS table_name,a.attname AS column_name,k.ordinality AS ordinal FROM pg_constraint c JOIN pg_class t ON t.oid=c.conrelid JOIN pg_namespace n ON n.oid=t.relnamespace CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY k(attnum,ordinality) JOIN pg_attribute a ON a.attrelid=t.oid AND a.attnum=k.attnum WHERE c.contype='p' ORDER BY n.nspname,t.relname,k.ordinality" :
            "SELECT TABLE_SCHEMA AS schema_name,TABLE_NAME AS table_name,COLUMN_NAME AS column_name,ORDINAL_POSITION AS ordinal FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA=DATABASE() AND CONSTRAINT_NAME='PRIMARY' ORDER BY TABLE_SCHEMA,TABLE_NAME,ORDINAL_POSITION";
        foreach (var row in await connection.RowsAsync(pkSql, token))
        {
            var pkTable = catalog.Tables.SingleOrDefault(t => t.Schema == row.S("schema_name") && t.Name == row.S("table_name"));
            if (pkTable == null) continue;
            pkTable.PrimaryKey.Add(row.S("column_name"));
            if (string.IsNullOrEmpty(pkTable.PrimaryKeyName) && row.GetValueOrDefault("pk_name")?.ToString() is { Length: > 0 } pkName)
                pkTable.PrimaryKeyName = pkName;
        }
        if (id == PostgreSql)
        {
            foreach (var row in await connection.RowsAsync("SELECT n.nspname AS schema_name,t.relname AS table_name,c.conname AS name,c.contype::text AS kind,pg_get_constraintdef(c.oid,true) AS definition FROM pg_constraint c JOIN pg_class t ON t.oid=c.conrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE c.contype IN ('p','u','f','c','x') ORDER BY n.nspname,t.relname,c.conname", token))
                catalog.Tables.SingleOrDefault(t => t.Schema == row.S("schema_name") && t.Name == row.S("table_name"))?.Constraints.Add(new(row.S("name"), row.S("kind"), row.S("definition")));
            foreach (var row in await connection.RowsAsync("SELECT n.nspname AS schema_name,t.relname AS table_name,i.relname AS name,pg_get_indexdef(i.oid) AS definition,x.indisunique AS unique_index FROM pg_index x JOIN pg_class t ON t.oid=x.indrelid JOIN pg_namespace n ON n.oid=t.relnamespace JOIN pg_class i ON i.oid=x.indexrelid WHERE NOT EXISTS(SELECT 1 FROM pg_constraint c WHERE c.conindid=i.oid) ORDER BY n.nspname,t.relname,i.relname", token))
                catalog.Tables.SingleOrDefault(t => t.Schema == row.S("schema_name") && t.Name == row.S("table_name"))?.Indexes.Add(new(row.S("name"), row.S("definition"), row.B("unique_index")));
            foreach (var row in await connection.RowsAsync("SELECT n.nspname AS schema_name,t.relname AS table_name FROM pg_class t JOIN pg_namespace n ON n.oid=t.relnamespace WHERE t.relkind='p' OR t.relispartition OR t.relrowsecurity OR t.relhasrules", token))
                catalog.Tables.SingleOrDefault(t => t.Schema == row.S("schema_name") && t.Name == row.S("table_name"))?.Unsupported.Add("Partitioning, row security or table rules require manual handling.");
            foreach (var table in catalog.Tables)
            {
                foreach (var column in table.Columns.Where(c => c.Default?.Contains("nextval(", StringComparison.OrdinalIgnoreCase) == true)) table.Unsupported.Add("Sequence default: " + column.Name);
                var parts = table.Columns.Select(c => provider.Quote(c.Name) + " " + c.NativeType + (c.Identity ? " GENERATED BY DEFAULT AS IDENTITY" : c.Generated != null ? " GENERATED ALWAYS AS (" + c.Generated + ") STORED" : c.Default != null ? " DEFAULT " + c.Default : "") + (c.Nullable ? "" : " NOT NULL")).ToList();
                parts.AddRange(table.Constraints.Where(c => c.Kind != "f").Select(c => "CONSTRAINT " + provider.Quote(c.Name) + " " + c.Definition));
                table.CreateSql = "CREATE TABLE " + provider.Qualified(table) + " (\n" + string.Join(",\n", parts) + "\n);\n" + string.Join(";\n", table.Indexes.Select(i => i.Definition)) + (table.Indexes.Count > 0 ? ";" : "");
            }
            var code = await connection.RowsAsync("SELECT schemaname AS schema_name,viewname AS name,'View' AS kind,definition FROM pg_views WHERE schemaname NOT IN ('pg_catalog','information_schema') UNION ALL SELECT n.nspname,p.proname || '(' || pg_get_function_identity_arguments(p.oid) || ')','Routine',pg_get_functiondef(p.oid) FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname NOT IN ('pg_catalog','information_schema') AND p.prokind IN ('f','p') UNION ALL SELECT n.nspname,g.tgname,'Trigger',pg_get_triggerdef(g.oid) FROM pg_trigger g JOIN pg_class t ON t.oid=g.tgrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE NOT g.tgisinternal ORDER BY 1,2,3", token);
            catalog.CodeObjects = code.Select(r => new DbCodeObject(r.S("schema_name"), r.S("name"), r.S("kind"), r.S("definition"))).ToList();
        }
        else if (id is MySql or MariaDb)
        {
            foreach (var table in catalog.Tables)
            {
                var ddl = await connection.RowsAsync("SHOW CREATE TABLE " + provider.Qualified(table), token);
                table.CreateSql = ddl[0].Values.Skip(1).First()?.ToString() ?? throw new InvalidOperationException("Table definition is unavailable.");
                // AUTO_INCREMENT is runtime data, not schema; use a canonical initial seed for comparison and creation.
                table.CreateSql = System.Text.RegularExpressions.Regex.Replace(table.CreateSql, @" AUTO_INCREMENT=\d+", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant) + ";";
                if (table.StorageEngine != "InnoDB") table.Unsupported.Add("Only InnoDB tables are supported for automated operations.");
                var indexes = await connection.RowsAsync("SELECT INDEX_NAME AS name,NON_UNIQUE AS non_unique,GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX) AS columns_list,MAX(SUB_PART IS NOT NULL) AS partial_index,MAX(COLUMN_NAME IS NULL) AS expression_index,MAX(INDEX_TYPE) AS index_type FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=@schema AND TABLE_NAME=@table AND INDEX_NAME<>'PRIMARY' GROUP BY INDEX_NAME,NON_UNIQUE ORDER BY INDEX_NAME", token, null, ("@schema", table.Schema), ("@table", table.Name));
                foreach (var ix in indexes) { table.Indexes.Add(new(ix.S("name"), ix.S("columns_list"), !ix.B("non_unique"))); if (ix.B("partial_index") || ix.B("expression_index") || ix.S("index_type") != "BTREE") table.Unsupported.Add("Special index: " + ix.S("name")); }
                var checks = await connection.RowsAsync("SELECT CONSTRAINT_NAME AS name,CONSTRAINT_TYPE AS kind FROM information_schema.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA=@schema AND TABLE_NAME=@table AND CONSTRAINT_TYPE='CHECK' ORDER BY CONSTRAINT_NAME", token, null, ("@schema", table.Schema), ("@table", table.Name));
                table.Constraints.AddRange(checks.Select(r => new DbConstraint(r.S("name"), "CHECK", "See original CREATE TABLE definition.")));
            }
            foreach (var r in await connection.RowsAsync("SELECT TABLE_SCHEMA AS schema_name,TABLE_NAME AS name,'View' AS kind,VIEW_DEFINITION AS definition FROM information_schema.VIEWS WHERE TABLE_SCHEMA=DATABASE() UNION ALL SELECT ROUTINE_SCHEMA,ROUTINE_NAME,ROUTINE_TYPE,ROUTINE_DEFINITION FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA=DATABASE() UNION ALL SELECT TRIGGER_SCHEMA,TRIGGER_NAME,'Trigger',ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE() ORDER BY 1,2,3", token)) catalog.CodeObjects.Add(new(r.S("schema_name"), r.S("name"), r.S("kind"), r.S("definition")));
        }
        else
        {
            foreach (var r in await connection.RowsAsync("SELECT s.name AS schema_name,t.name AS table_name,c.name AS name,c.definition FROM sys.check_constraints c JOIN sys.tables t ON t.object_id=c.parent_object_id JOIN sys.schemas s ON s.schema_id=t.schema_id ORDER BY s.name,t.name,c.name", token)) catalog.Tables.Single(t => t.Schema == r.S("schema_name") && t.Name == r.S("table_name")).Constraints.Add(new(r.S("name"), "CHECK", r.S("definition")));
            var ixrows = await connection.RowsAsync("SELECT s.name AS schema_name,t.name AS table_name,i.name AS name,i.is_unique AS unique_index,i.type AS index_type,i.has_filter AS filtered,i.filter_definition AS filter_def,ic.is_included_column AS included,c.name AS column_name,ic.key_ordinal AS ordinal,ic.index_column_id AS col_order FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=t.object_id AND c.column_id=ic.column_id WHERE i.is_primary_key=0 AND i.index_id>0 ORDER BY s.name,t.name,i.name,ic.is_included_column,ic.key_ordinal,ic.index_column_id", token);
            foreach (var group in ixrows.GroupBy(r => (r.S("schema_name"), r.S("table_name"), r.S("name"))))
            {
                var t = catalog.Tables.Single(x => x.Schema == group.Key.Item1 && x.Name == group.Key.Item2);
                string keyCols = string.Join(",", group.Where(r => !r.B("included")).Select(r => r.S("column_name")));
                string incCols = string.Join(",", group.Where(r => r.B("included")).Select(r => r.S("column_name")));
                bool isFiltered = group.First().B("filtered");
                string filterDef = group.First().S("filter_def");
                string def = keyCols
                    + (string.IsNullOrEmpty(incCols) ? "" : $"|INCLUDE:{incCols}")
                    + (!isFiltered ? "" : !string.IsNullOrWhiteSpace(filterDef) ? $"|WHERE:{filterDef}" : "|FILTERED");
                t.Indexes.Add(new(group.Key.Item3, def, group.First().B("unique_index")));
                if ((isFiltered && string.IsNullOrWhiteSpace(filterDef)) || group.Any(r => r.N("index_type") is not (1 or 2)))
                    t.Unsupported.Add("Special index: " + group.Key.Item3);
            }
            foreach (var r in await connection.RowsAsync("SELECT s.name AS schema_name,t.name AS table_name FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.temporal_type<>0 OR t.is_memory_optimized=1 OR t.is_filetable=1", token)) catalog.Tables.Single(t => t.Schema == r.S("schema_name") && t.Name == r.S("table_name")).Unsupported.Add("Temporal, ledger, file or memory-optimized table.");
            foreach (var r in await connection.RowsAsync("SELECT s.name AS schema_name,o.name AS name,o.type_desc AS kind,m.definition FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id LEFT JOIN sys.sql_modules m ON m.object_id=o.object_id WHERE o.type IN ('V','P','FN','IF','TF','TR') AND o.is_ms_shipped=0 ORDER BY s.name,o.name", token))
            {
                string def = r.S("definition");
                if (catalog.LimitedMetadata && string.IsNullOrEmpty(def)) continue;
                catalog.CodeObjects.Add(new(r.S("schema_name"), r.S("name"), r.S("kind"), def));
            }
            foreach (var t in catalog.Tables)
            {
                if (!catalog.LimitedMetadata)
                    t.CreateSql = "-- SQL Server schema operations use DacFx.\n-- " + t.Key;
            }
        }
        // Read FK column pairs without parsing vendor SQL. Grouping preserves multi-column ordering.
        {
            string fkSql = ForeignKeyQuery(id);
            foreach (var g in (await connection.RowsAsync(fkSql, token)).GroupBy(r => (r.S("schema_name"), r.S("table_name"), r.S("name"))))
                catalog.Tables.Single(t => t.Schema == g.Key.Item1 && t.Name == g.Key.Item2).ForeignKeys.Add(new(g.Key.Item3, g.Select(r => r.S("column_name")).ToArray(), g.First().S("ref_schema"), g.First().S("ref_table"), g.Select(r => r.S("ref_column")).ToArray(), g.First().S("update_rule"), g.First().S("delete_rule")));
        }
        if (id == SqlServer && catalog.LimitedMetadata)
        {
            foreach (var t in catalog.Tables)
                t.CreateSql = BuildSqlTableDisplayDdl(provider, t);
        }
        return catalog;
    }

    public static string BuildSqlTableCreateOnly(IDatabaseProvider provider, DbTable t)
    {
        string qualified = provider.Qualified(t);
        string lit = qualified.Replace("'", "''");
        var parts = t.Columns.Select(c =>
            provider.Quote(c.Name) + " " + c.NativeType
            + (c.Identity ? $" IDENTITY({(string.IsNullOrEmpty(c.IdentitySeed) ? "1" : c.IdentitySeed)},{(string.IsNullOrEmpty(c.IdentityIncrement) ? "1" : c.IdentityIncrement)})" : "")
            + (!string.IsNullOrWhiteSpace(c.Default) && string.IsNullOrWhiteSpace(c.Generated) ? $" DEFAULT {c.Default}" : "")
            + (c.Nullable ? " NULL" : " NOT NULL")).ToList();
        if (t.PrimaryKey.Count > 0)
            parts.Add("PRIMARY KEY (" + string.Join(", ", t.PrimaryKey.Select(provider.Quote)) + ")");
        var lines = new List<string>
        {
            $"IF OBJECT_ID(N'{lit}', N'U') IS NULL\nBEGIN\n    CREATE TABLE {qualified} (\n        {string.Join(",\n        ", parts)}\n    );\nEND"
        };
        foreach (var ix in t.Indexes)
            lines.Add(BuildSqlIndexCreate(provider, t, ix));
        return string.Join("\n", lines);
    }

    public static string BuildSqlIndexCreate(IDatabaseProvider provider, DbTable t, DbIndex ix)
    {
        string qualified = provider.Qualified(t);
        string raw = ix.Definition;
        string whereClause = "";
        int whereIdx = raw.IndexOf("|WHERE:", StringComparison.OrdinalIgnoreCase);
        if (whereIdx >= 0)
        {
            whereClause = $" WHERE {raw[(whereIdx + 7)..]}";
            raw = raw[..whereIdx];
        }
        else if (raw.EndsWith("|FILTERED", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[..^9];
        }
        int incIdx = raw.IndexOf("|INCLUDE:", StringComparison.OrdinalIgnoreCase);
        string keyPart = incIdx >= 0 ? raw[..incIdx] : raw;
        string incPart = incIdx >= 0 ? raw[(incIdx + 9)..] : "";
        string keys = string.Join(", ", keyPart.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(provider.Quote));
        string includeClause = string.IsNullOrWhiteSpace(incPart)
            ? ""
            : $" INCLUDE ({string.Join(", ", incPart.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(provider.Quote))})";
        return $"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'{ix.Name.Replace("'", "''")}' AND object_id = OBJECT_ID(N'{qualified.Replace("'", "''")}'))\n    CREATE {(ix.Unique ? "UNIQUE " : "")}INDEX {provider.Quote(ix.Name)} ON {qualified} ({keys}){includeClause}{whereClause};";
    }

    internal static string BuildSqlTableDisplayDdl(IDatabaseProvider provider, DbTable t)
    {
        var lines = new List<string> { BuildSqlTableCreateOnly(provider, t) };
        foreach (var fk in t.ForeignKeys)
            lines.Add(BuildSqlForeignKeyAdd(provider, t, fk));
        return string.Join("\n", lines);
    }

    internal static string BuildSqlForeignKeyAdd(IDatabaseProvider provider, DbTable t, DbForeignKey fk)
    {
        string qualified = provider.Qualified(t);
        string action = (fk.DeleteRule is "CASCADE" or "SET NULL" or "SET DEFAULT" ? $" ON DELETE {fk.DeleteRule}" : "") +
                        (fk.UpdateRule is "CASCADE" or "SET NULL" or "SET DEFAULT" ? $" ON UPDATE {fk.UpdateRule}" : "");
        return $"IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'{fk.Name.Replace("'", "''")}' AND parent_object_id = OBJECT_ID(N'{qualified.Replace("'", "''")}'))\n    ALTER TABLE {qualified} ADD CONSTRAINT {provider.Quote(fk.Name)} FOREIGN KEY ({string.Join(", ", fk.Columns.Select(provider.Quote))}) REFERENCES {provider.Quote(fk.ReferencedSchema)}.{provider.Quote(fk.ReferencedTable)} ({string.Join(", ", fk.ReferencedColumns.Select(provider.Quote))}){action};";
    }
}
