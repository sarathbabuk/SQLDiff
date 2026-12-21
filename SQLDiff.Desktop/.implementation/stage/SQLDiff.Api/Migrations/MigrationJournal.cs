using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Migrations;

/// <summary>SQLite provides cross-process serialization. Protected payloads include credentials and integrity protection.</summary>
public sealed class MigrationJournal
{
    public string DirectoryPath { get; }
    private readonly string _connectionString;
    private readonly PasswordProtector _protector;
    public MigrationJournal(string stateDirectory)
    {
        DirectoryPath = Path.Combine(stateDirectory, "migrations"); Directory.CreateDirectory(DirectoryPath);
        if (OperatingSystem.IsWindows())
        {
            var security = new DirectorySecurity(); security.SetAccessRuleProtection(true, false);
            var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Windows identity is unavailable.");
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(DirectoryPath).SetAccessControl(security);
        }
        _protector = new PasswordProtector(Path.Combine(stateDirectory, ".keys"), "MigrationJournal.Payload.v1");
        _connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(DirectoryPath, "jobs.db"), Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 15 }.ConnectionString;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; CREATE TABLE IF NOT EXISTS schema_version(version INTEGER NOT NULL); INSERT INTO schema_version SELECT 1 WHERE NOT EXISTS(SELECT 1 FROM schema_version); CREATE TABLE IF NOT EXISTS plans(id TEXT PRIMARY KEY,payload TEXT NOT NULL); CREATE TABLE IF NOT EXISTS jobs(id TEXT PRIMARY KEY,plan_id TEXT NOT NULL UNIQUE,payload TEXT NOT NULL);";
        command.ExecuteNonQuery(); command.CommandText = "SELECT version FROM schema_version";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1) throw new InvalidOperationException("Unsupported migration journal version.");
    }
    private SqliteConnection Open() { var c = new SqliteConnection(_connectionString); c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;"; cmd.ExecuteNonQuery(); return c; }
    private string Encode<T>(T value) => _protector.Protect(JsonSerializer.Serialize(value));
    private T Decode<T>(string value) => JsonSerializer.Deserialize<T>(_protector.Unprotect(value)) ?? throw new InvalidOperationException("Migration journal payload is invalid.");
    public void SavePlan(MigrationPlan plan)
    {
        using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "INSERT INTO plans(id,payload) VALUES($id,$payload)"; cmd.Parameters.AddWithValue("$id", plan.Id); cmd.Parameters.AddWithValue("$payload", Encode(plan)); cmd.ExecuteNonQuery();
    }
    public MigrationPlan LoadPlan(string id)
    {
        using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT payload FROM plans WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        var plan = Decode<MigrationPlan>(cmd.ExecuteScalar()?.ToString() ?? throw new InvalidOperationException("Migration plan not found."));
        if (plan.Version != 1 || plan.Id != id || MigrationService.PlanHash(plan) != plan.Hash) throw new InvalidOperationException("Migration plan integrity check failed.");
        return plan;
    }
    public MigrationJob Approve(MigrationPlan plan)
    {
        var job = new MigrationJob(Guid.NewGuid().ToString("N"), plan.Hash, "Approved", "Run", 0, null, DateTimeOffset.UtcNow, "Approved; launch worker to begin.", 0, null, "Keep source writes paused in offline mode and target reserved. Resume explicitly after restart.") {
            SourceProvider = plan.Request.Source.Provider, SourceServer = plan.Request.Source.Server, SourceDatabase = plan.Request.Source.Database,
            TargetProvider = plan.Request.Target.Provider, TargetServer = plan.Request.Target.Server, TargetDatabase = plan.Request.Target.Database, Mode = plan.Request.Mode };
        using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "INSERT INTO jobs(id,plan_id,payload) VALUES($id,$plan,$payload)";
        cmd.Parameters.AddWithValue("$id", job.Id); cmd.Parameters.AddWithValue("$plan", plan.Id); cmd.Parameters.AddWithValue("$payload", Encode(job)); cmd.ExecuteNonQuery(); return job;
    }
    public MigrationJob Job(string id)
    {
        using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT payload FROM jobs WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        var job = Decode<MigrationJob>(cmd.ExecuteScalar()?.ToString() ?? throw new InvalidOperationException("Migration job not found."));
        if (job.Id != id) throw new InvalidOperationException("Job identity mismatch."); return job;
    }
    public MigrationPlan PlanForJob(string id)
    {
        using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT plan_id FROM jobs WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); return LoadPlan(cmd.ExecuteScalar()?.ToString() ?? throw new InvalidOperationException("Job not found."));
    }
    public IReadOnlyList<MigrationJob> Jobs()
    {
        using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT payload FROM jobs ORDER BY rowid DESC"; using var reader = cmd.ExecuteReader(); var result = new List<MigrationJob>(); while (reader.Read()) result.Add(Decode<MigrationJob>(reader.GetString(0))); return result;
    }
    public MigrationJob Update(string id, Func<MigrationJob, MigrationJob> mutate)
    {
        using var c = Open(); using var transaction = c.BeginTransaction(deferred: false); using var cmd = c.CreateCommand(); cmd.Transaction = transaction;
        cmd.CommandText = "SELECT payload FROM jobs WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        var before = Decode<MigrationJob>(cmd.ExecuteScalar()?.ToString() ?? throw new InvalidOperationException("Job not found."));
        var after = mutate(before) with { Updated = DateTimeOffset.UtcNow };
        if (after.Id != before.Id || after.PlanHash != before.PlanHash) throw new InvalidOperationException("Immutable job binding changed.");
        cmd.CommandText = "UPDATE jobs SET payload=$payload WHERE id=$id"; cmd.Parameters.AddWithValue("$payload", Encode(after)); cmd.ExecuteNonQuery(); transaction.Commit(); return after;
    }
    public FileStream Lease(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidOperationException("Invalid job identifier.");
        return new FileStream(Path.Combine(DirectoryPath, id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
}
