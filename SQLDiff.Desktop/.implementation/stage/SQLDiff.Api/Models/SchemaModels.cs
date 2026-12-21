using System.Collections.Generic;

namespace SQLDiff.Api.Models
{
    public class ConnectionConfig
    {
        public string Provider { get; set; } = "SqlServer";
        public int? Port { get; set; }
        public string Authentication { get; set; } = "Legacy";
        public string? CredentialProfileId { get; set; }
        public string Server { get; set; } = "";
        public string Database { get; set; } = "";
        public bool UseSqlAuthentication { get; set; }
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public bool TrustServerCertificate { get; set; } = false;
        public bool Encrypt { get; set; } = true;
        public bool MultiSubnetFailover { get; set; } = true;
        public int ConnectionTimeout { get; set; } = 15;

        public string ToConnectionString()
        {
            if (Provider != "SqlServer") throw new InvalidOperationException("Use the selected database provider connection factory.");
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
            {
                DataSource = Port.HasValue ? Server + "," + Port.Value : Server,
                InitialCatalog = Database,
                TrustServerCertificate = TrustServerCertificate,
                Encrypt = Encrypt,
                ConnectTimeout = ConnectionTimeout > 0 ? ConnectionTimeout : 15,
                MultiSubnetFailover = MultiSubnetFailover
            };

            if (Authentication == "Password" || (Authentication == "Legacy" && UseSqlAuthentication))
            {
                builder.UserID = Username;
                builder.Password = Password;
            }
            else
            {
                builder.IntegratedSecurity = true;
            }

            return builder.ConnectionString;
        }
    }

    public class DatabaseSchema
    {
        public string DatabaseVersion { get; set; } = "";
        public Dictionary<string, TableSchema> Tables { get; set; } = new();
        public Dictionary<string, RoutineSchema> Routines { get; set; } = new(); // Stored Procs & Functions
        public Dictionary<string, ViewSchema> Views { get; set; } = new();
    }

    public class TableSchema
    {
        public string SchemaName { get; set; } = "";
        public string TableName { get; set; } = "";
        public string FullName => $"[{SchemaName}].[{TableName}]";
        public List<ColumnSchema> Columns { get; set; } = new();
        public List<IndexSchema> Indexes { get; set; } = new();
        public List<ForeignKeySchema> ForeignKeys { get; set; } = new();
        public string DdlText { get; set; } = "";
    }

    public class ColumnSchema
    {
        public string ColumnName { get; set; } = "";
        public string DataType { get; set; } = "";
        public int MaxLength { get; set; }
        public int Precision { get; set; }
        public int Scale { get; set; }
        public bool IsNullable { get; set; }
        public bool IsPrimaryKey { get; set; }
        public bool IsIdentity { get; set; }
        public string? DefaultValue { get; set; }
    }

    public class IndexSchema
    {
        public string IndexName { get; set; } = "";
        public bool IsUnique { get; set; }
        public bool IsPrimaryKey { get; set; }
        public List<string> Columns { get; set; } = new();
    }

    public class ForeignKeySchema
    {
        public string KeyName { get; set; } = "";
        public string SchemaName { get; set; } = "";
        public string TableName { get; set; } = "";
        public List<string> LocalColumns { get; set; } = new();
        public string ReferencedSchema { get; set; } = "";
        public string ReferencedTable { get; set; } = "";
        public List<string> ReferencedColumns { get; set; } = new();
    }

    public class ViewSchema
    {
        public string SchemaName { get; set; } = "";
        public string ViewName { get; set; } = "";
        public string FullName => $"[{SchemaName}].[{ViewName}]";
        public string Definition { get; set; } = "";
    }

    public class RoutineSchema
    {
        public string SchemaName { get; set; } = "";
        public string RoutineName { get; set; } = "";
        public string RoutineType { get; set; } = ""; // PROCEDURE or FUNCTION
        public string FullName => $"[{SchemaName}].[{RoutineName}]";
        public string Definition { get; set; } = "";
    }

    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    public enum DiffStatus
    {
        Identical,
        OnlyInSource,
        OnlyInTarget,
        Different
    }

    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    public enum RiskLevel
    {
        None,
        Low,
        Medium,
        High
    }

    public class CompareRequest
    {
        public ConnectionConfig Source { get; set; } = new();
        public ConnectionConfig Target { get; set; } = new();
    }

    public class DiffItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Type { get; set; } = ""; // Table, View, Procedure, Function, Foreign Key
        public DiffStatus Status { get; set; }
        public string SourceDdl { get; set; } = "";
        public string TargetDdl { get; set; } = "";
        public string SyncScript { get; set; } = "";
        public string RollbackScript { get; set; } = "";
        public RiskLevel RiskLevel { get; set; } = RiskLevel.None;
        public List<string> RiskReasons { get; set; } = new();
    }

    public class CompareResult
    {
        public string Fingerprint { get; set; } = "";
        public List<DiffItem> DiffItems { get; set; } = new();
        public string Summary { get; set; } = "";
        public string SourceVersion { get; set; } = "";
        public string TargetVersion { get; set; } = "";
    }

    public class SyncRequest
    {
        public ConnectionConfig Target { get; set; } = new();
        public List<DiffItem> ItemsToSync { get; set; } = new();
    }

    public class SyncResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public string ConsolidatedScript { get; set; } = "";
        public string RollbackScript { get; set; } = "";
    }

    public class ExecuteSyncRequest
    {
        public ConnectionConfig? Source { get; set; }
        public List<string> SelectedItemIds { get; set; } = new();
        public string ComparisonFingerprint { get; set; } = "";
        public bool IsRollback { get; set; }
        public ConnectionConfig Target { get; set; } = new();
        public string Script { get; set; } = "";
    }

    public class ExecuteSyncResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public List<string> Logs { get; set; } = new();
        public double ElapsedMilliseconds { get; set; }
        public int BatchesExecuted { get; set; }
    }

    public class RollbackRequest
    {
        public ConnectionConfig Target { get; set; } = new();
        public List<DiffItem> ItemsToSync { get; set; } = new();
    }

    public class RollbackResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public string RollbackScript { get; set; } = "";
    }
}

