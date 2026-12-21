using System.Text;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using SQLDiff.Api.Migrations;
using SQLDiff.Api.Models;
using SQLDiff.Api.Providers;
using SQLDiff.Api.Services;

namespace SQLDiff.Tests;

public sealed class ProviderAndMigrationTests
{
    private static ConnectionConfig Config(string provider = "SqlServer") => new() { Provider = provider, Server = "localhost", Database = "test", Username = "app", Password = "credential-marker-f87c", Authentication = "Password", UseSqlAuthentication = true };
    private static DbTable Table(string schema = "dbo", string name = "Items") => new() { Schema = schema, Name = name, Columns = [new("Id", "int", "int", false, 1)], PrimaryKey = ["Id"], CreateSql = "CREATE TABLE Items(Id int PRIMARY KEY);", StorageEngine = "InnoDB" };
    private static (MigrationRequest Request, DbCatalog Source, DbCatalog Target) Fixture() => (new() { Source = Config(), Target = Config("MySql"), Mode = "Offline", Mappings = [new("dbo", "Items", "test", "items")] },
        new() { Provider = "SqlServer", Database = "test", Tables = [Table()] }, new() { Provider = "MySql", Database = "test" });
    [Fact] public void LegacyConnectionsDefaultToSqlServer() { Assert.Equal("SqlServer", new ConnectionConfig().Provider); Assert.Equal("Legacy", new ConnectionConfig().Authentication); }
    [Fact] public void UnknownProviderAndInvalidPortAreRejected() { var r = new ProviderRegistry(new()); Assert.Throws<InvalidOperationException>(() => r.Get("arbitrary")); var c = Config(); c.Port = 70000; Assert.Throws<InvalidOperationException>(() => r.Resolve(c)); }
    [Theory] [InlineData("SqlServer", "[a]]b]", "a]b")] [InlineData("PostgreSql", "\"a\"\"b\"", "a\"b")] [InlineData("MySql", "`a``b`", "a`b")]
    public void IdentifiersAreQuoted(string provider, string expected, string identifier) => Assert.Equal(expected, new RelationalProvider(provider).Quote(identifier));
    [Fact] public void PostgreSqlTlsVerifiesIdentityByDefault()
    {
        using var c = new RelationalProvider("PostgreSql").CreateConnection(Config("PostgreSql"));
        var b = new NpgsqlConnectionStringBuilder(c.ConnectionString); Assert.Equal(SslMode.VerifyFull, b.SslMode); Assert.Equal(5432, b.Port);
    }
    [Theory] [InlineData("MySql")] [InlineData("MariaDb")]
    public void MySqlTlsVerifiesIdentityByDefault(string provider)
    {
        using var c = new RelationalProvider(provider).CreateConnection(Config(provider)); var b = new MySqlConnectionStringBuilder(c.ConnectionString); Assert.Equal(MySqlSslMode.VerifyFull, b.SslMode); Assert.False(b.AllowLoadLocalInfile);
    }
    [Fact] public void SqlClientCannotAccidentallyOpenAnotherProvider() => Assert.Throws<InvalidOperationException>(() => Config("MySql").ToConnectionString());
    [Fact] public void IncompleteMetadataPrivilegesAndRoleOnlyGrantsAreRejected()
    {
        Assert.True(MetadataPrivileges.HasCompleteMySqlMetadata(["GRANT ALL PRIVILEGES ON *.* TO 'test'@'localhost'"], "test", false));
        Assert.True(MetadataPrivileges.HasCompleteMySqlMetadata(["GRANT SELECT, SHOW VIEW, TRIGGER ON `test`.* TO 'test'@'localhost'", "GRANT SHOW_ROUTINE ON *.* TO 'test'@'localhost'"], "test", false));
        Assert.False(MetadataPrivileges.HasCompleteMySqlMetadata(["GRANT SELECT ON `test`.* TO 'test'@'localhost'"], "test", false));
        Assert.False(MetadataPrivileges.HasCompleteMySqlMetadata(["GRANT 'reader'@'%' TO 'test'@'localhost'"], "test", false));
        Assert.False(MetadataPrivileges.HasCompleteMySqlMetadata(["GRANT ALL PRIVILEGES ON *.* TO 'test'@'localhost'", "REVOKE SELECT ON `hidden`.* FROM 'test'@'localhost'"], "test", false));
    }
    [Fact] public void MySqlComparisonUsesLogicalTableNamesAcrossDatabases()
    {
        var a = new DbCatalog { Provider = "MySql", Database = "source", Tables = [Table("source")] }; var b = new DbCatalog { Provider = "MySql", Database = "target", Tables = [Table("target")] };
        Assert.Empty(ProviderRegistry.Compare(a, b).DiffItems);
        b.Tables[0].Columns.Add(new("Other", "int", "int", true, 2)); Assert.Single(ProviderRegistry.Compare(a, b).DiffItems);
    }
    [Fact] public void AssessmentAcceptsSupportedEmptyTargetMapping()
    {
        var (r, s, t) = Fixture(); var a = MigrationService.BuildAssessment(r, s, t, new RelationalProvider(t.Provider)); Assert.True(a.CanApprove); Assert.Contains("PRIMARY KEY", a.Tables[0].CreateSql);
    }
    [Fact] public void ExistingTargetDataAndObjectsBlockMigration()
    {
        var (r, s, t) = Fixture(); t.Tables.Add(Table("test")); Assert.False(MigrationService.BuildAssessment(r, s, t, new RelationalProvider(t.Provider)).CanApprove);
    }
    [Fact] public void EverySourceTableRequiresAnExplicitMapping()
    {
        var (r, s, t) = Fixture(); r.Mappings.Clear(); Assert.False(MigrationService.BuildAssessment(r, s, t, new RelationalProvider(t.Provider)).CanApprove);
    }
    [Fact] public void CaseCollidingTargetNamesBlockMigration()
    {
        var (r, s, t) = Fixture(); s.Tables.Add(Table("dbo", "items2")); r.Mappings.Add(new("dbo", "items2", "test", "items")); Assert.False(MigrationService.BuildAssessment(r, s, t, new RelationalProvider(t.Provider)).CanApprove);
    }
    [Fact] public void DatabaseCodeRequiresManualConversionAcknowledgment()
    {
        var (r, s, t) = Fixture(); s.CodeObjects.Add(new("dbo", "View1", "View", "SELECT Id FROM dbo.Items"));
        Assert.False(MigrationService.BuildAssessment(r, s, t, new RelationalProvider(t.Provider)).CanApprove); r.AcceptManualCodeConversion = true;
        var a = MigrationService.BuildAssessment(r, s, t, new RelationalProvider(t.Provider)); Assert.True(a.CanApprove); Assert.Single(a.ManualObjects);
    }
    [Fact] public void MissingPrimaryKeyBlocksResumableMigration()
    {
        var (r, s, t) = Fixture(); s.Tables[0].PrimaryKey.Clear(); Assert.False(MigrationService.BuildAssessment(r, s, t, new RelationalProvider(t.Provider)).CanApprove);
    }
    [Fact] public void DecimalOverflowAndGeneratedExpressionsAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() => TypeMapping.Map(new("N", "decimal(65,2)", "decimal", true, 1, Precision: 65, Scale: 2), "MySql", "SqlServer"));
        Assert.Throws<InvalidOperationException>(() => TypeMapping.Map(new("N", "int", "int", true, 1, Generated: "Id+1"), "SqlServer", "MySql"));
    }
    [Fact] public void MySqlUnsignedBigintMapsWithoutOverflow() => Assert.Equal("decimal(20,0)", TypeMapping.Map(new("N", "bigint unsigned", "bigint", false, 1), "MySql", "SqlServer"));
    [Fact] public void ExactDecimalNormalizationDoesNotRoundAtDotNetPrecision()
    {
        Assert.Equal("12345678901234567890123456789012345678.12", CanonicalValues.NormalizeDecimal("+012345678901234567890123456789012345678.1200"));
        Assert.Equal("0", CanonicalValues.NormalizeDecimal("-00.000"));
    }
    [Fact] public void ConstantDefaultsAreTranslatedButFunctionsAreBlocked()
    {
        Assert.Equal("42", TypeMapping.DefaultSql(new("N", "int", "int", false, 1, Default: "((42))")));
        Assert.Throws<InvalidOperationException>(() => TypeMapping.DefaultSql(new("T", "datetime", "datetime", false, 1, Default: "getdate()")));
    }
    [Fact] public void InvalidUnicodeCannotBeSilentlyReplaced()
    {
        Assert.Throws<EncoderFallbackException>(() => CanonicalValues.RowDigest("", ["\ud800"], [new("a", "a", "nvarchar(max)", true, false)]));
    }
    [Fact] public async Task AFailedOrStaleCopyBatchCannotAdvanceDataOrCheckpoint()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using (var setup = connection.CreateCommand()) { setup.CommandText = "CREATE TABLE Target(Id integer PRIMARY KEY CHECK(Id>0)); CREATE TABLE Checkpoints(job_id text,table_id text,rows_done integer,digest text,complete integer); INSERT INTO Checkpoints VALUES('job','table',0,'',0);"; await setup.ExecuteNonQueryAsync(); }
        var table = new MappedTable { Columns = [new("Id", "Id", "int", false, false)] }; var writer = new MigrationTargetWriter(new RelationalProvider("SqlServer"));
        await Assert.ThrowsAsync<SqliteException>(() => writer.CopyBatchAsync(connection, "Target", table, "Checkpoints", "job", "table", [new object?[] { 1 }, new object?[] { -1 }], 2, "bad", CancellationToken.None));
        await using var count = connection.CreateCommand(); count.CommandText = "SELECT COUNT(*) FROM Target"; Assert.Equal(0L, await count.ExecuteScalarAsync());
        count.CommandText = "SELECT rows_done FROM Checkpoints"; Assert.Equal(0L, await count.ExecuteScalarAsync());
        await writer.CopyBatchAsync(connection, "Target", table, "Checkpoints", "job", "table", [new object?[] { 1 }, new object?[] { 2 }], 2, "committed", CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CopyBatchAsync(connection, "Target", table, "Checkpoints", "job", "table", [new object?[] { 3 }], 2, "stale", CancellationToken.None));
        count.CommandText = "SELECT COUNT(*) FROM Target"; Assert.Equal(2L, await count.ExecuteScalarAsync()); count.CommandText = "SELECT digest FROM Checkpoints"; Assert.Equal("committed", await count.ExecuteScalarAsync());
    }
    [Fact] public void AmbiguousTemporalSemanticsAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() => TypeMapping.Map(new("T", "datetime2(7)", "datetime2", true, 1, Scale: 7), "SqlServer", "MySql"));
        Assert.Throws<InvalidOperationException>(() => TypeMapping.Map(new("T", "time", "time", true, 1), "MySql", "SqlServer"));
    }
    [Fact] public void PlanHashBindsMappingsButDoesNotPublishAPasswordHashOracle()
    {
        var plan = new MigrationPlan { Request = Fixture().Request }; var hash = MigrationService.PlanHash(plan); plan.Request.Source.Password = "another-secret"; Assert.Equal(hash, MigrationService.PlanHash(plan));
        plan.Request.Mappings[0] = new("dbo", "Items", "test", "Other"); Assert.NotEqual(hash, MigrationService.PlanHash(plan));
    }
    [Fact] public void ApprovalRequiresPauseExclusiveTargetAndExactHash()
    {
        var p = new MigrationPlan { Hash = "hash", Request = Fixture().Request }; var a = new MigrationApproval { PlanHash = "hash", TargetDatabaseConfirmation = "test", AcknowledgeRisk = true, TargetExclusive = true };
        Assert.Throws<InvalidOperationException>(() => MigrationService.CheckApproval(p, a)); a.SourceWritesPaused = true; MigrationService.CheckApproval(p, a); a.PlanHash = "tampered"; Assert.Throws<InvalidOperationException>(() => MigrationService.CheckApproval(p, a));
    }
    [Fact] public void CanonicalHashDistinguishesNullEmptyAndFieldBoundaries()
    {
        var columns = new[] { new ColumnMapping("a", "a", "nvarchar(max)", true, false), new ColumnMapping("b", "b", "nvarchar(max)", true, false) };
        Assert.NotEqual(CanonicalValues.RowDigest("", [null, ""], columns), CanonicalValues.RowDigest("", ["", ""], columns));
        Assert.NotEqual(CanonicalValues.RowDigest("", ["ab", "c"], columns), CanonicalValues.RowDigest("", ["a", "bc"], columns));
    }
    [Fact] public void CanonicalHashPreservesUnicodeBinaryAndNumericValues()
    {
        var columns = new[] { new ColumnMapping("a", "a", "decimal(20,0)", false, false), new ColumnMapping("b", "b", "nvarchar(max)", true, false), new ColumnMapping("c", "c", "varbinary(max)", true, false) };
        Assert.Equal(CanonicalValues.RowDigest("", [42L, "日本😀", new byte[] { 0, 255 }], columns), CanonicalValues.RowDigest("", [42m, "日本😀", new byte[] { 0, 255 }], columns));
    }
    [Fact] public void ProtectedJournalPersistsAcrossInstancesAndRejectsTampering()
    {
        using var temp = new Temp(); var journal = new MigrationJournal(temp.Path); var p = new MigrationPlan { Request = Fixture().Request }; p.Hash = MigrationService.PlanHash(p); journal.SavePlan(p); var job = journal.Approve(p);
        Assert.Equal(p.Hash, new MigrationJournal(temp.Path).PlanForJob(job.Id).Hash);
        Assert.DoesNotContain(p.Request.Source.Password, Encoding.UTF8.GetString(File.ReadAllBytes(System.IO.Path.Combine(journal.DirectoryPath, "jobs.db"))));
        using var c = new SqliteConnection("Data Source=" + System.IO.Path.Combine(journal.DirectoryPath, "jobs.db")); c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "UPDATE plans SET payload='protected:v1:corrupted'"; cmd.ExecuteNonQuery(); Assert.ThrowsAny<Exception>(() => journal.LoadPlan(p.Id));
    }
    [Fact] public void JournalSerializesConcurrentUpdatesAndEnforcesSingleOwner()
    {
        using var temp = new Temp(); var j = new MigrationJournal(temp.Path); var p = new MigrationPlan(); p.Hash = MigrationService.PlanHash(p); j.SavePlan(p); var job = j.Approve(p);
        Parallel.For(0, 20, _ => j.Update(job.Id, v => v with { RowsCopied = v.RowsCopied + 1 })); Assert.Equal(20, j.Job(job.Id).RowsCopied);
        using (j.Lease(job.Id)) Assert.Throws<IOException>(() => j.Lease(job.Id));
    }
    [Fact] public void SavedCredentialsCannotCrossProviderOrPortBindings()
    {
        using var temp = new Temp(); var service = new ProfileService(System.IO.Path.Combine(temp.Path, "profiles.json")); var config = Config("MySql");
        service.SaveProfile(new() { Id = "profile1", Name = "MySQL", Config = config, RememberPassword = true });
        var engine = new DacComparisonEngine(service); var used = Config("MySql"); used.Password = ""; used.CredentialProfileId = "profile1";
        Assert.Equal(config.Password, engine.Resolve(used).Password); used.Provider = "MariaDb"; Assert.Throws<InvalidOperationException>(() => engine.Resolve(used)); used.Provider = "MySql"; used.Port = 3307; Assert.Throws<InvalidOperationException>(() => engine.Resolve(used));
        used.Port = null; used.TrustServerCertificate = true; Assert.Throws<InvalidOperationException>(() => engine.Resolve(used));
    }
    private sealed class Temp : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SQLDiff_ProviderTests_" + Guid.NewGuid().ToString("N"));
        public Temp() => Directory.CreateDirectory(Path);
        public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(Path, true); }
    }
}
