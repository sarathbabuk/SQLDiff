using System;
using System.Collections.Generic;
using System.Data;
using Microsoft.Data.SqlClient;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services
{
    public class SchemaReader
    {
        public static DatabaseSchema ReadSchema(ConnectionConfig config)
        {
            var schema = new DatabaseSchema();
            string connectionString = config.ToConnectionString();

            using var connection = new SqlConnection(connectionString);
            connection.Open();

            // 0. Read SQL Server Version
            schema.DatabaseVersion = GetDatabaseVersion(connection);

            // 1. Read Tables
            ReadTables(connection, schema.Tables);

            // 2. Read Columns
            ReadColumns(connection, schema.Tables);

            // 3. Read Indexes
            ReadIndexes(connection, schema.Tables);

            // 4. Read Foreign Keys
            ReadForeignKeys(connection, schema.Tables);

            // 5. Read Views
            ReadViews(connection, schema.Views);

            // 6. Read Routines (Procedures / Functions)
            ReadRoutines(connection, schema.Routines);

            // 7. Generate Table DDLs
            foreach (var table in schema.Tables.Values)
            {
                table.DdlText = GenerateTableDdl(table);
            }

            return schema;
        }

        private static void ReadTables(SqlConnection conn, Dictionary<string, TableSchema> tables)
        {
            string query = @"
                SELECT t.name AS TableName, s.name AS SchemaName
                FROM sys.tables t
                INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
                WHERE t.is_ms_shipped = 0 ORDER BY s.name, t.name";

            using var cmd = new SqlCommand(query, conn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var schemaName = reader.GetString(1);
                var tableName = reader.GetString(0);
                var fullName = $"[{schemaName}].[{tableName}]";
                tables[fullName] = new TableSchema
                {
                    SchemaName = schemaName,
                    TableName = tableName
                };
            }
        }

        private static void ReadColumns(SqlConnection conn, Dictionary<string, TableSchema> tables)
        {
            string query = @"
                SELECT 
                    s.name AS SchemaName,
                    t.name AS TableName,
                    c.name AS ColumnName,
                    ty.name AS DataType,
                    c.max_length AS MaxLength,
                    c.precision AS Precision,
                    c.scale AS Scale,
                    c.is_nullable AS IsNullable,
                    c.is_identity AS IsIdentity,
                    dc.definition AS DefaultValue,
                    ISNULL((SELECT 1 FROM sys.index_columns ic 
                            INNER JOIN sys.indexes i ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                            WHERE ic.object_id = c.object_id AND ic.column_id = c.column_id AND i.is_primary_key = 1), 0) AS IsPrimaryKey
                FROM sys.columns c
                INNER JOIN sys.tables t ON c.object_id = t.object_id
                INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
                INNER JOIN sys.types ty ON c.user_type_id = ty.user_type_id
                LEFT JOIN sys.default_constraints dc ON c.default_object_id = dc.object_id
                WHERE t.is_ms_shipped = 0 ORDER BY s.name, t.name, c.column_id";

            using var cmd = new SqlCommand(query, conn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var schemaName = reader.GetString(0);
                var tableName = reader.GetString(1);
                var fullName = $"[{schemaName}].[{tableName}]";

                if (tables.TryGetValue(fullName, out var table))
                {
                    table.Columns.Add(new ColumnSchema
                    {
                        ColumnName = reader.GetString(2),
                        DataType = reader.GetString(3),
                        MaxLength = reader.GetInt16(4),
                        Precision = reader.GetByte(5),
                        Scale = reader.GetByte(6),
                        IsNullable = reader.GetBoolean(7),
                        IsIdentity = reader.GetBoolean(8),
                        DefaultValue = reader.IsDBNull(9) ? null : reader.GetString(9),
                        IsPrimaryKey = reader.GetInt32(10) == 1
                    });
                }
            }
        }

        private static void ReadIndexes(SqlConnection conn, Dictionary<string, TableSchema> tables)
        {
            string query = @"
                SELECT 
                    s.name AS SchemaName,
                    t.name AS TableName,
                    i.name AS IndexName,
                    i.is_unique AS IsUnique,
                    i.is_primary_key AS IsPrimaryKey,
                    c.name AS ColumnName, ic.is_included_column
                FROM sys.indexes i
                INNER JOIN sys.tables t ON i.object_id = t.object_id
                INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
                INNER JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                INNER JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
                WHERE t.is_ms_shipped = 0 AND i.is_disabled = 0
                ORDER BY s.name, t.name, i.index_id, ic.key_ordinal, ic.index_column_id";

            using var cmd = new SqlCommand(query, conn);
            using var reader = cmd.ExecuteReader();
            var indexMap = new Dictionary<string, IndexSchema>();

            while (reader.Read())
            {
                var schemaName = reader.GetString(0);
                var tableName = reader.GetString(1);
                var tableFullName = $"[{schemaName}].[{tableName}]";
                var indexName = reader.IsDBNull(2) ? "" : reader.GetString(2);
                if (string.IsNullOrEmpty(indexName)) continue;

                var isUnique = reader.GetBoolean(3);
                var isPrimaryKey = reader.GetBoolean(4);
                var columnName = reader.GetString(5);

                var mapKey = $"{tableFullName}_{indexName}";
                if (!indexMap.TryGetValue(mapKey, out var idx))
                {
                    idx = new IndexSchema
                    {
                        IndexName = indexName,
                        IsUnique = isUnique,
                        IsPrimaryKey = isPrimaryKey
                    };
                    indexMap[mapKey] = idx;
                    if (tables.TryGetValue(tableFullName, out var table))
                    {
                        table.Indexes.Add(idx);
                    }
                }
                if (!reader.GetBoolean(6)) idx.Columns.Add(columnName);
            }
        }

        private static void ReadForeignKeys(SqlConnection conn, Dictionary<string, TableSchema> tables)
        {
            string query = @"
                SELECT 
                    fk.name AS KeyName,
                    s.name AS SchemaName,
                    t.name AS TableName,
                    c.name AS LocalColumn,
                    rs.name AS ReferencedSchema,
                    rt.name AS ReferencedTable,
                    rc.name AS ReferencedColumn
                FROM sys.foreign_keys fk
                INNER JOIN sys.tables t ON fk.parent_object_id = t.object_id
                INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
                INNER JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
                INNER JOIN sys.columns c ON fkc.parent_object_id = c.object_id AND fkc.parent_column_id = c.column_id
                INNER JOIN sys.tables rt ON fk.referenced_object_id = rt.object_id
                INNER JOIN sys.schemas rs ON rt.schema_id = rs.schema_id
                INNER JOIN sys.columns rc ON fkc.referenced_object_id = rc.object_id AND fkc.referenced_column_id = rc.column_id
                ORDER BY s.name, t.name, fk.name, fkc.constraint_column_id";

            using var cmd = new SqlCommand(query, conn);
            using var reader = cmd.ExecuteReader();
            var fkMap = new Dictionary<string, ForeignKeySchema>();

            while (reader.Read())
            {
                var keyName = reader.GetString(0);
                var schemaName = reader.GetString(1);
                var tableName = reader.GetString(2);
                var localCol = reader.GetString(3);
                var refSchema = reader.GetString(4);
                var refTable = reader.GetString(5);
                var refCol = reader.GetString(6);

                var tableFullName = $"[{schemaName}].[{tableName}]";
                var mapKey = $"{tableFullName}_{keyName}";

                if (!fkMap.TryGetValue(mapKey, out var fk))
                {
                    fk = new ForeignKeySchema
                    {
                        KeyName = keyName,
                        SchemaName = schemaName,
                        TableName = tableName,
                        ReferencedSchema = refSchema,
                        ReferencedTable = refTable
                    };
                    fkMap[mapKey] = fk;
                    if (tables.TryGetValue(tableFullName, out var table))
                    {
                        table.ForeignKeys.Add(fk);
                    }
                }
                fk.LocalColumns.Add(localCol);
                fk.ReferencedColumns.Add(refCol);
            }
        }

        private static void ReadViews(SqlConnection conn, Dictionary<string, ViewSchema> views)
        {
            string query = @"
                SELECT v.name AS ViewName, s.name AS SchemaName, m.definition AS Definition
                FROM sys.views v
                INNER JOIN sys.schemas s ON v.schema_id = s.schema_id
                INNER JOIN sys.sql_modules m ON v.object_id = m.object_id
                WHERE v.is_ms_shipped = 0";

            using var cmd = new SqlCommand(query, conn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var schemaName = reader.GetString(1);
                var viewName = reader.GetString(0);
                var fullName = $"[{schemaName}].[{viewName}]";
                views[fullName] = new ViewSchema
                {
                    SchemaName = schemaName,
                    ViewName = viewName,
                    Definition = reader.IsDBNull(2) ? "" : reader.GetString(2)
                };
            }
        }

        private static void ReadRoutines(SqlConnection conn, Dictionary<string, RoutineSchema> routines)
        {
            string query = @"
                SELECT r.ROUTINE_NAME, r.SPECIFIC_SCHEMA, r.ROUTINE_TYPE, m.definition AS Definition
                FROM INFORMATION_SCHEMA.ROUTINES r
                INNER JOIN sys.schemas s ON r.SPECIFIC_SCHEMA = s.name
                INNER JOIN sys.objects o ON o.name = r.ROUTINE_NAME AND o.schema_id = s.schema_id
                INNER JOIN sys.sql_modules m ON o.object_id = m.object_id
                WHERE o.is_ms_shipped = 0";

            using var cmd = new SqlCommand(query, conn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var schemaName = reader.GetString(1);
                var routineName = reader.GetString(0);
                var type = reader.GetString(2);
                var fullName = $"[{schemaName}].[{routineName}]";
                routines[fullName] = new RoutineSchema
                {
                    SchemaName = schemaName,
                    RoutineName = routineName,
                    RoutineType = type,
                    Definition = reader.IsDBNull(3) ? "" : reader.GetString(3)
                };
            }
        }

        public static string GenerateTableDdl(TableSchema table)
        {
            var lines = new List<string>();
            lines.Add($"IF OBJECT_ID(N'{table.FullName}', N'U') IS NULL");
            lines.Add("BEGIN");
            lines.Add($"    CREATE TABLE {table.FullName} (");

            var colLines = new List<string>();
            foreach (var col in table.Columns)
            {
                string colLine = $"        [{col.ColumnName}] {GetDataTypeString(col)}";
                if (col.IsIdentity)
                {
                    colLine += " IDENTITY(1,1)";
                }
                colLine += col.IsNullable ? " NULL" : " NOT NULL";
                if (!string.IsNullOrEmpty(col.DefaultValue))
                {
                    colLine += $" DEFAULT {col.DefaultValue}";
                }
                colLines.Add(colLine);
            }

            lines.Add(string.Join(",\n", colLines));
            lines.Add("    );");
            lines.Add("END;");

            // Constraints and Indexes
            foreach (var idx in table.Indexes)
            {
                if (idx.IsPrimaryKey)
                {
                    lines.Add($"IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'PK_{table.TableName}' AND parent_object_id = OBJECT_ID(N'{table.FullName}'))");
                    lines.Add($"    ALTER TABLE {table.FullName} ADD CONSTRAINT [PK_{table.TableName}] PRIMARY KEY ({string.Join(", ", idx.Columns.ConvertAll(c => $"[{c}]"))});");
                }
                else
                {
                    string uniqueStr = idx.IsUnique ? "UNIQUE " : "";
                    lines.Add($"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{idx.IndexName}' AND object_id = OBJECT_ID(N'{table.FullName}'))");
                    lines.Add($"    CREATE {uniqueStr}INDEX [{idx.IndexName}] ON {table.FullName} ({string.Join(", ", idx.Columns.ConvertAll(c => $"[{c}]"))});");
                }
            }

            foreach (var fk in table.ForeignKeys)
            {
                lines.Add($"IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{fk.KeyName}' AND parent_object_id = OBJECT_ID(N'{table.FullName}'))");
                lines.Add($"    ALTER TABLE {table.FullName} ADD CONSTRAINT [{fk.KeyName}] FOREIGN KEY ({string.Join(", ", fk.LocalColumns.ConvertAll(c => $"[{c}]"))}) REFERENCES [{fk.ReferencedSchema}].[{fk.ReferencedTable}] ({string.Join(", ", fk.ReferencedColumns.ConvertAll(c => $"[{c}]"))});");
            }

            return string.Join("\n", lines);
        }


        private static string GetDataTypeString(ColumnSchema col)
        {
            var type = col.DataType.ToLower();
            if (type == "varchar" || type == "nvarchar" || type == "char" || type == "nchar" || type == "varbinary" || type == "binary")
            {
                string len = col.MaxLength == -1 ? "MAX" : col.MaxLength.ToString();
                // nvarchar / nchar are 2 bytes per char in SQL Server, adjust displayed value if wanted, but MaxLength returns internal byte storage length
                if ((type == "nvarchar" || type == "nchar") && col.MaxLength != -1)
                {
                    len = (col.MaxLength / 2).ToString();
                }
                return $"{col.DataType}({len})";
            }
            if (type == "decimal" || type == "numeric")
            {
                return $"{col.DataType}({col.Precision},{col.Scale})";
            }
            return col.DataType;
        }

        private static string GetDatabaseVersion(SqlConnection conn)
        {
            try
            {
                using var cmd = new SqlCommand("SELECT @@VERSION", conn);
                var versionStr = cmd.ExecuteScalar() as string;
                if (!string.IsNullOrEmpty(versionStr))
                {
                    var lines = versionStr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length > 0)
                    {
                        return lines[0].Trim();
                    }
                }
                return conn.ServerVersion;
            }
            catch
            {
                try
                {
                    return conn.ServerVersion;
                }
                catch
                {
                    return "Unknown SQL Server Version";
                }
            }
        }

        public static bool TestConnection(ConnectionConfig config, out string message)
        {
            try
            {
                using var conn = new SqlConnection(config.ToConnectionString());
                conn.Open();
                message = "Connection successful.";
                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        public static List<string> GetDatabases(ConnectionConfig config)
        {
            var databases = new List<string>();
            var masterConfig = new ConnectionConfig
            {
                Server = config.Server,
                Database = "master",
                UseSqlAuthentication = config.UseSqlAuthentication,
                Username = config.Username,
                Password = config.Password,
                TrustServerCertificate = config.TrustServerCertificate,
                Encrypt = config.Encrypt,
                MultiSubnetFailover = config.MultiSubnetFailover,
                ConnectionTimeout = config.ConnectionTimeout
            };

            using var conn = new SqlConnection(masterConfig.ToConnectionString());
            conn.Open();
            using var cmd = new SqlCommand("SELECT name FROM sys.databases WHERE state_desc = 'ONLINE' ORDER BY name", conn);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                databases.Add(reader.GetString(0));
            }
            return databases;
        }
    }
}
