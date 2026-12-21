using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SQLDiff.Api.Services;

public sealed record AuditEvent(string PlanId, string Action, string TargetServer, string TargetDatabase,
    string ScriptHash, string[] Objects, bool AllowDataLoss, string Outcome) { public string? ReviewNote { get; init; } }
public sealed record AuditRecord(long Sequence, DateTimeOffset Timestamp, string Actor, AuditEvent Event, string PreviousHash, string Hash);
public sealed record AuditHead(long Sequence, string Hash);

/// <summary>Append-only, keyed hash chain with a separately protected head to detect edits and truncation.</summary>
public sealed class AuditStore
{
    private readonly string _directory;
    private readonly PasswordProtector _protector;
    private static readonly object Gate = new();
    public AuditStore(string directory)
    {
        _directory = Path.Combine(directory, "audit");
        Directory.CreateDirectory(_directory);
        _protector = new PasswordProtector(Path.Combine(directory, ".keys"));
    }
    private string FileName(string name) => Path.Combine(_directory, name);
    private byte[] Key()
    {
        if (File.Exists(FileName("key"))) return Convert.FromBase64String(_protector.Unprotect(File.ReadAllText(FileName("key"))));
        if (File.Exists(FileName("events.jsonl")) || File.Exists(FileName("head"))) throw new InvalidOperationException("Audit key is missing. Deployment is disabled until the audit store is recovered.");
        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(FileName("key"), _protector.Protect(Convert.ToBase64String(key)));
        File.WriteAllText(FileName("events.jsonl"), "");
        WriteHead(new(0, ""));
        return key;
    }
    private string Mac(byte[] key, AuditRecord record) => Convert.ToHexString(HMACSHA256.HashData(key,
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record with { Hash = "" }))));
    private void WriteHead(AuditHead head)
    {
        var temporary = FileName("head.tmp");
        File.WriteAllText(temporary, _protector.Protect(JsonSerializer.Serialize(head)));
        File.Move(temporary, FileName("head"), true);
    }
    private List<AuditRecord> ReadVerified(byte[] key)
    {
        if (!File.Exists(FileName("events.jsonl")) || !File.Exists(FileName("head"))) throw new InvalidOperationException("Audit records or integrity anchor are missing.");
        var records = new List<AuditRecord>();
        string previous = "";
        foreach (var line in File.ReadLines(FileName("events.jsonl")))
        {
            var record = JsonSerializer.Deserialize<AuditRecord>(line) ?? throw new InvalidOperationException("Invalid audit record.");
            if (record.Sequence != records.Count + 1 || record.PreviousHash != previous || record.Hash != Mac(key, record)) throw new InvalidOperationException("Audit integrity check failed. Deployment is disabled.");
            records.Add(record); previous = record.Hash;
        }
        var head = JsonSerializer.Deserialize<AuditHead>(_protector.Unprotect(File.ReadAllText(FileName("head"))))!;
        if (head.Sequence != records.Count || head.Hash != previous) throw new InvalidOperationException("Audit history was truncated or its integrity anchor is inconsistent.");
        return records;
    }
    private Mutex FileMutex() => new(false, "SQLDiffAudit_" + DacComparisonEngine.Hash(Path.GetFullPath(_directory).ToUpperInvariant())[..24]);
    public IReadOnlyList<AuditRecord> Read()
    {
        lock (Gate)
        {
            using var mutex = FileMutex();
            bool held = false;
            try { try { held = mutex.WaitOne(TimeSpan.FromSeconds(10)); } catch (AbandonedMutexException) { held = true; }
                if (!held) throw new InvalidOperationException("Audit store is busy."); return ReadVerified(Key()); }
            finally { if (held) mutex.ReleaseMutex(); }
        }
    }

    public void EnsureReadyForTarget(string server, string database)
    {
        var unresolved = Read().Where(r => r.Event.TargetServer == server && r.Event.TargetDatabase == database)
            .GroupBy(r => r.Event.PlanId).Select(g => g.Last()).FirstOrDefault(r => NeedsReview(r.Event.Outcome));
        if (unresolved != null) throw new InvalidOperationException("A previous deployment requires review. Inspect database state and acknowledge audit plan " + unresolved.Event.PlanId + " before deploying again.");
    }
    public static bool NeedsReview(string outcome) => outcome is "Running" or "AppliedVerificationIncomplete" or "CancelledReviewRequired" or "FailedReviewRequired";
    public void AcknowledgeReview(string planId, string confirmation, string note)
    {
        var record = Read().LastOrDefault(r => r.Event.PlanId == planId) ?? throw new InvalidOperationException("Audit plan was not found.");
        if (!NeedsReview(record.Event.Outcome)) throw new InvalidOperationException("This plan does not require review.");
        if (confirmation != record.Event.TargetDatabase || note.Trim().Length < 20 || note.Length > 1000)
            throw new InvalidOperationException("Confirm the exact target database and record a review note of 20 to 1000 characters.");
        Append(record.Event with { Action = "ReviewAcknowledged", Outcome = "Reviewed", ReviewNote = note.Trim() });
    }

    public AuditRecord Append(AuditEvent auditEvent)
    {
        lock (Gate)
        {
            using var mutex = FileMutex(); bool held = false;
            try
            {
                try { held = mutex.WaitOne(TimeSpan.FromSeconds(10)); } catch (AbandonedMutexException) { held = true; }
                if (!held) throw new InvalidOperationException("Audit store is busy.");
                var key = Key(); var records = ReadVerified(key);
                var record = new AuditRecord(records.Count + 1, DateTimeOffset.UtcNow, Environment.UserDomainName + "\\" + Environment.UserName, auditEvent, records.LastOrDefault()?.Hash ?? "", "");
                record = record with { Hash = Mac(key, record) };
                using (var stream = new FileStream(FileName("events.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
                { var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record) + "\n"); stream.Write(bytes); stream.Flush(true); }
                WriteHead(new(record.Sequence, record.Hash));
                return record;
            }
            finally { if (held) mutex.ReleaseMutex(); }
        }
    }
}
