using SQLDiff.Api.Models;
using SQLDiff.Api.Providers;

namespace SQLDiff.Api.Migrations;

public sealed class MigrationRequest
{
    public ConnectionConfig Source { get; set; } = new();
    public ConnectionConfig Target { get; set; } = new();
    public string Mode { get; set; } = "LowDowntime";
    public List<TableMapping> Mappings { get; set; } = [];
    public bool AcceptManualCodeConversion { get; set; }
}
public sealed record TableMapping(string SourceSchema, string SourceTable, string TargetSchema, string TargetTable);
public sealed record MigrationIssue(string Severity, string Object, string Message);
public sealed record ColumnMapping(string Source, string Target, string TargetType, bool Nullable, bool Identity, string? DefaultSql = null);
public sealed class MappedTable
{
    public TableMapping Mapping { get; set; } = new("", "", "", "");
    public List<ColumnMapping> Columns { get; set; } = [];
    public List<string> PrimaryKey { get; set; } = [];
    public string CreateSql { get; set; } = "";
    public List<string> PostCopySql { get; set; } = [];
}
public sealed class MigrationAssessment
{
    public string SourceFingerprint { get; set; } = "";
    public string TargetFingerprint { get; set; } = "";
    public List<MigrationIssue> Issues { get; set; } = [];
    public List<MappedTable> Tables { get; set; } = [];
    public List<DbCodeObject> ManualObjects { get; set; } = [];
    public List<string> CaptureInstructions { get; set; } = [];
    public long EstimatedBytes { get; set; }
    public bool CanApprove => Tables.Count > 0 && Issues.All(i => i.Severity != "Blocker");
}
public sealed class MigrationPlan
{
    public int Version { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Hash { get; set; } = "";
    public MigrationRequest Request { get; set; } = new();
    public MigrationAssessment Assessment { get; set; } = new();
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Expires { get; set; } = DateTimeOffset.UtcNow.AddMinutes(30);
}
public sealed record MigrationPlanSummary(string Id, string Hash, DateTimeOffset Expires, MigrationAssessment Assessment);
public sealed class MigrationApproval
{
    public string PlanHash { get; set; } = "";
    public string TargetDatabaseConfirmation { get; set; } = "";
    public bool AcknowledgeRisk { get; set; }
    public bool SourceWritesPaused { get; set; }
    public bool TargetExclusive { get; set; }
}
public sealed record MigrationJob(string Id, string PlanHash, string State, string RequestedAction, long RowsCopied, string? CurrentTable,
    DateTimeOffset Updated, string Message, double RowsPerSecond, double? CaptureLagSeconds, string RecoveryInstructions)
{
    public string? TargetFingerprint { get; init; }
    public string SourceProvider { get; init; } = "";
    public string SourceServer { get; init; } = "";
    public string SourceDatabase { get; init; } = "";
    public string TargetProvider { get; init; } = "";
    public string TargetServer { get; init; } = "";
    public string TargetDatabase { get; init; } = "";
    public string Mode { get; init; } = "Offline";
}

public static class MigrationStates
{
    public static readonly string[] Resumable = ["Approved", "Paused", "Interrupted"];
    public static readonly string[] Active = ["Starting", "Copying", "Validating", "CatchingUp"];
}
