using SQLDiff.Api.Services;

namespace SQLDiff.Tests;

public class EnterpriseSecurityTests
{
    [Fact]
    public void SessionRequiresExactRandomSecret()
    {
        var session = new DesktopSession();
        Assert.True(session.Validate(session.Token));
        Assert.False(session.Validate(null)); Assert.False(session.Validate(""));
        Assert.False(session.Validate(new DesktopSession().Token));
        Assert.False(session.Validate(session.Token[..63]));
    }

    [Fact]
    public void SqlBatchParserPreservesGoInsideStringsAndComments()
    {
        var batches = SqlBatchParser.Parse("SELECT N'first\nGO\nlast' AS [Text];\nGO\n/* comment\nGO\n*/\nSELECT 2;\nGO -- real delimiter\n");
        Assert.Equal(2, batches.Count);
        Assert.Contains("first\nGO\nlast", batches[0]);
        Assert.Contains("SELECT 2", batches[1]);
    }

    [Fact]
    public void InvalidSqlFailsBeforeExecution() => Assert.Throws<InvalidOperationException>(() => SqlBatchParser.Parse("SELECT 'unterminated"));

    [Fact]
    public void SecureConnectionsAreTheDefault()
    {
        var config = new Api.Models.ConnectionConfig();
        Assert.True(config.Encrypt); Assert.False(config.TrustServerCertificate);
    }


    [Fact]
    public void UnresolvedAuditBlocksDeploymentUntilExplicitReviewedAcknowledgment()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SQLDiff_AuditTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AuditStore(directory);
            store.Append(new("one", "ExecutionStarted", "server", "database", "hash", [], false, "Running"));
            Assert.Throws<InvalidOperationException>(() => store.EnsureReadyForTarget("server", "database"));
            Assert.Throws<InvalidOperationException>(() => store.AcknowledgeReview("one", "wrong", "The database was inspected and recovered."));
            store.AcknowledgeReview("one", "database", "The database was inspected and recovered from its approved backup.");
            store.EnsureReadyForTarget("server", "database");
            Assert.Equal("Reviewed", store.Read().Last().Event.Outcome);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void AuditDetectsChangesAndTruncation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SQLDiff_AuditTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var audit = new AuditStore(directory);
            var entry = new AuditEvent("plan", "ExecutionStarted", "server", "database", "hash", ["table"], false, "Running");
            audit.Append(entry); audit.Append(entry with { Action = "ExecutionVerified", Outcome = "Succeeded" });
            Assert.Equal(2, new AuditStore(directory).Read().Count);
            string file = Path.Combine(directory, "audit", "events.jsonl");
            var original = File.ReadAllText(file);
            File.WriteAllText(file, original.Replace("database", "tampered"));
            Assert.Throws<InvalidOperationException>(() => audit.Read());
            File.WriteAllLines(file, original.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(1));
            Assert.Throws<InvalidOperationException>(() => audit.Read());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
