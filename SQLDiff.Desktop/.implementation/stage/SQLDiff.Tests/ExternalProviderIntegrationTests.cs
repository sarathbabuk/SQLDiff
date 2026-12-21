using System.Text.Json;
using SQLDiff.Api.Models;
using SQLDiff.Api.Providers;
using SQLDiff.Api.Services;
using SQLDiff.Api.Migrations;

namespace SQLDiff.Tests;

public sealed class ExternalProviderFactAttribute : FactAttribute
{
    public ExternalProviderFactAttribute(string provider) { if (!ProviderTestEnvironment.Available(provider)) Skip = "Set " + ProviderTestEnvironment.Variable(provider) + " to JSON test connection config or " + ProviderTestEnvironment.Variable(provider) + "_PROFILE to a saved profile name/ID. Tests create/drop disposable databases only."; }
}
public sealed class CrossEngineTheoryAttribute : TheoryAttribute
{
    public CrossEngineTheoryAttribute() { if (!ProviderTestEnvironment.Available("SqlServer") || !ProviderTestEnvironment.Available("MySql")) Skip = "Provide dedicated SQL Server and MySQL test connections for cross-engine qualification."; }
}
internal static class ProviderTestEnvironment
{
    public static string Variable(string provider) => "SQLDIFF_TEST_" + provider.ToUpperInvariant();
    private static string? Value(string name) => Environment.GetEnvironmentVariable(name) ?? (OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) : null);
    public static bool Available(string provider) => !string.IsNullOrWhiteSpace(Value(Variable(provider))) || !string.IsNullOrWhiteSpace(Value(Variable(provider) + "_PROFILE")) || (provider == "SqlServer" && !string.IsNullOrWhiteSpace(Value("SQLDIFF_TEST_SERVER")));
    public static ConnectionConfig Connection(string provider)
    {
        ConnectionConfig config;
        if (Value(Variable(provider)) is { Length: > 0 } json) config = JsonSerializer.Deserialize<ConnectionConfig>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        else if (Value(Variable(provider) + "_PROFILE") is { Length: > 0 } name)
        {
            var profiles = new ProfileService(); var selected = profiles.GetAll().Profiles.Single(p => p.Id == name || p.Name == name);
            config = JsonSerializer.Deserialize<ConnectionConfig>(JsonSerializer.Serialize(selected.Config))!;
        }
        else if (provider == "SqlServer" && Value("SQLDIFF_TEST_SERVER") is { Length: > 0 } server) config = new() { Server = server, Database = "master", TrustServerCertificate = true };
        else throw new InvalidOperationException("Dedicated test connection not configured.");
        if (config.Provider != provider) throw new InvalidOperationException("Test provider/config mismatch.");
        return new ProviderRegistry(new DacComparisonEngine(new ProfileService())).Resolve(config);
    }
}

internal sealed class DisposableProviderDatabases : IAsyncDisposable
{
    private readonly string _prefix = "sqldiff_it_" + Guid.NewGuid().ToString("N");
    private readonly ConnectionConfig _admin;
    public ConnectionConfig Source { get; }
    public ConnectionConfig Target { get; }
    public string StateDirectory { get; } = Path.Combine(Path.GetTempPath(), "SQLDiff_ProviderIT_" + Guid.NewGuid().ToString("N"));
    public DisposableProviderDatabases(string provider)
    {
        _admin = ProviderTestEnvironment.Connection(provider);
        ConnectionConfig Clone(string suffix) { var c = JsonSerializer.Deserialize<ConnectionConfig>(JsonSerializer.Serialize(_admin))!; c.CredentialProfileId = null; c.Database = _prefix + suffix; return c; }
        Source = Clone("_s"); Target = Clone("_t");
    }
    public async Task CreateAsync()
    {
        var provider = new RelationalProvider(_admin.Provider); await using var c = provider.CreateConnection(_admin); await c.OpenAsync();
        foreach (var name in new[] { Source.Database, Target.Database })
        { await using var command = c.Command("CREATE DATABASE " + provider.Quote(name) + (_admin.Provider is "MySql" or "MariaDb" ? " CHARACTER SET utf8mb4 COLLATE utf8mb4_bin" : "")); await command.ExecuteNonQueryAsync(); }
    }
    public static async Task Sql(ConnectionConfig config, string text)
    {
        await using var c = new RelationalProvider(config.Provider).CreateConnection(config); await c.OpenAsync(); await using var cmd = c.Command(text); await cmd.ExecuteNonQueryAsync();
    }
    public async ValueTask DisposeAsync()
    {
        var provider = new RelationalProvider(_admin.Provider); await using var c = provider.CreateConnection(_admin); await c.OpenAsync();
        foreach (var name in new[] { Source.Database, Target.Database })
        {
            if (name != _prefix + "_s" && name != _prefix + "_t") throw new InvalidOperationException("Fixture cleanup target escaped generated names.");
            string sql = _admin.Provider == "SqlServer" ? "IF DB_ID(N'" + name + "') IS NOT NULL BEGIN ALTER DATABASE " + provider.Quote(name) + " SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE " + provider.Quote(name) + "; END" : "DROP DATABASE IF EXISTS " + provider.Quote(name) + (_admin.Provider == "PostgreSql" ? " WITH (FORCE)" : "");
            await using var cmd = c.Command(sql); await cmd.ExecuteNonQueryAsync();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(StateDirectory)) Directory.Delete(StateDirectory, true);
    }
}

public sealed class ExternalProviderIntegrationTests
{
    [ExternalProviderFact("PostgreSql")]
    public async Task PostgreSqlDiagramPreservesCompositeForeignKeyPairs()
    {
        await using var db = new DisposableProviderDatabases("PostgreSql"); await db.CreateAsync();
        await DisposableProviderDatabases.Sql(db.Source, "CREATE TABLE public.parent(a int NOT NULL,b int NOT NULL,PRIMARY KEY(a,b)); CREATE TABLE public.child(id int PRIMARY KEY,a int,b int,FOREIGN KEY(a,b) REFERENCES public.parent(a,b) ON DELETE CASCADE);");
        var graph = await new SchemaDiagramService(new ProviderRegistry(new())).ReadAsync(db.Source, CancellationToken.None);
        var edge = Assert.Single(graph.Relationships); Assert.Equal(new[] { "a", "b" }, edge.SourceColumns); Assert.Equal(new[] { "a", "b" }, edge.TargetColumns); Assert.Equal("CASCADE", edge.DeleteRule);
    }
    [ExternalProviderFact("PostgreSql")] public Task PostgreSqlCreatesAndVerifiesAnApprovedTable() => Deploy("PostgreSql");
    [ExternalProviderFact("MySql")] public Task MySqlCreatesAndVerifiesAnApprovedTable() => Deploy("MySql");
    [ExternalProviderFact("MariaDb")] public Task MariaDbCreatesAndVerifiesAnApprovedTable() => Deploy("MariaDb");
    private static async Task Deploy(string provider)
    {
        await using var db = new DisposableProviderDatabases(provider); await db.CreateAsync();
        await DisposableProviderDatabases.Sql(db.Source, provider == "PostgreSql" ? "CREATE TABLE public.items (id integer NOT NULL PRIMARY KEY, label varchar(40)); CREATE INDEX ix_items_label ON public.items(label);" : "CREATE TABLE items(id int NOT NULL PRIMARY KEY,label varchar(40),INDEX ix_items_label(label)) ENGINE=InnoDB;");
        var registry = new ProviderRegistry(new()); var compared = await registry.CompareAsync(new() { Source = db.Source, Target = db.Target }, CancellationToken.None);
        var service = new ProviderDeploymentService(registry, new AuditStore(db.StateDirectory));
        var plan = await service.GenerateAsync(new() { Source = db.Source, Target = db.Target, ComparisonFingerprint = compared.Fingerprint, SelectedItemIds = compared.DiffItems.Select(i => i.Id).ToList() }, CancellationToken.None);
        var result = await service.ExecuteAsync(new() { PlanId = plan.PlanId, ScriptHash = plan.ScriptHash, Script = plan.ConsolidatedScript, TargetDatabaseConfirmation = db.Target.Database, AcknowledgeRisk = true }, CancellationToken.None);
        Assert.True(result.Success); Assert.Empty((await registry.CompareAsync(new() { Source = db.Source, Target = db.Target }, CancellationToken.None)).DiffItems);
    }
    [CrossEngineTheory]
    [InlineData("SqlServer", "MySql", false)] [InlineData("MySql", "SqlServer", false)]
    [InlineData("SqlServer", "MySql", true)] [InlineData("MySql", "SqlServer", true)]
    public async Task OfflineMigrationResumesAndValidatesOrRejectsTargetTampering(string sourceId, string targetId, bool tamper)
    {
        await using var sourceDb = new DisposableProviderDatabases(sourceId); await using var targetDb = new DisposableProviderDatabases(targetId); await sourceDb.CreateAsync(); await targetDb.CreateAsync();
        var source = sourceDb.Source; var target = targetDb.Target; var sp = new RelationalProvider(sourceId); var tp = new RelationalProvider(targetId);
        string sourceSchema = sourceId == "SqlServer" ? "dbo" : source.Database;
        string targetSchema = targetId == "SqlServer" ? "dbo" : target.Database;
        string parent = sp.Quote(sourceSchema) + "." + sp.Quote("parent");
        await DisposableProviderDatabases.Sql(source, "CREATE TABLE " + parent + "(id int " + (sourceId == "SqlServer" ? "IDENTITY(1,1)" : "AUTO_INCREMENT") + " NOT NULL PRIMARY KEY,label " + (sourceId == "SqlServer" ? "nvarchar(40)" : "varchar(40)") + ",amount decimal(38,4) NOT NULL DEFAULT 0);");
        string literal = sourceId == "SqlServer" ? "N'日本😀'" : "'日本😀'";
        for (int chunk = 0; chunk < 3; chunk++) await DisposableProviderDatabases.Sql(source, "INSERT INTO " + parent + "(label,amount) VALUES " + string.Join(",", Enumerable.Range(0, 86).Select(_ => "(" + literal + ",123456789012345678901234567890.1234)")));
        await DisposableProviderDatabases.Sql(source, (sourceId == "SqlServer" ? "SET IDENTITY_INSERT " + parent + " ON; " : "") + "INSERT INTO " + parent + "(id,label,amount) VALUES(1000,'deleted',0); DELETE FROM " + parent + " WHERE id=1000;" + (sourceId == "SqlServer" ? " SET IDENTITY_INSERT " + parent + " OFF;" : ""));
        string child = sp.Quote(sourceSchema) + "." + sp.Quote("child");
        await DisposableProviderDatabases.Sql(source, "CREATE TABLE " + child + "(id int NOT NULL PRIMARY KEY,parent_id int NOT NULL,CONSTRAINT fk_child_parent FOREIGN KEY(parent_id) REFERENCES " + parent + "(id))" + (sourceId == "MySql" ? " ENGINE=InnoDB" : "") + ";");
        await DisposableProviderDatabases.Sql(source, "INSERT INTO " + child + "(id,parent_id) VALUES " + string.Join(",", Enumerable.Range(1, 258).Select(i => "(" + i + "," + i + ")")));
        var registry = new ProviderRegistry(new()); var journal = new MigrationJournal(sourceDb.StateDirectory); var audit = new AuditStore(sourceDb.StateDirectory); var service = new MigrationService(registry, journal, audit);
        var request = new MigrationRequest { Source = source, Target = target, Mode = "Offline", Mappings = [new(sourceSchema, "parent", targetSchema, "parent"),new(sourceSchema, "child", targetSchema, "child")] };
        var assessment = await service.AssessAsync(request, CancellationToken.None); Assert.True(assessment.CanApprove, string.Join(";", assessment.Issues.Select(i => i.Message)));
        var plan = await service.CreatePlanAsync(request, CancellationToken.None); var approval = new MigrationApproval { PlanHash = plan.Hash, TargetDatabaseConfirmation = target.Database, AcknowledgeRisk = true, SourceWritesPaused = true, TargetExclusive = true };
        var job = await service.ApproveAsync(plan.Id, approval, CancellationToken.None);
        var first = new MigrationWorker(registry, journal, audit, _ => journal.Update(job.Id, j => j with { RequestedAction = "Pause" }));
        Assert.Equal(0, await first.RunAsync(job.Id, CancellationToken.None)); Assert.Equal("Paused", journal.Job(job.Id).State);
        if (tamper)
        {
            bool childPaused = journal.Job(job.Id).CurrentTable?.Contains("child", StringComparison.Ordinal) == true;
            await DisposableProviderDatabases.Sql(target, "UPDATE " + tp.Quote(targetSchema) + "." + tp.Quote(childPaused ? "child" : "parent") + (childPaused ? " SET parent_id=999 WHERE id=1" : " SET amount=0 WHERE id=1"));
        }
        service.Action(job.Id, "Resume", approval); var worker = new MigrationWorker(registry, journal, audit);
        int exit = await worker.RunAsync(job.Id, CancellationToken.None);
        if (tamper) { Assert.Equal(1, exit); Assert.Equal("Interrupted", journal.Job(job.Id).State); return; }
        Assert.Equal(0, exit); Assert.Equal("AwaitingCutover", journal.Job(job.Id).State);
        Assert.Equal("Completed", (await worker.CutoverAsync(job.Id, approval, CancellationToken.None)).State);
        string targetParent = tp.Quote(targetSchema) + "." + tp.Quote("parent"); await DisposableProviderDatabases.Sql(target, "INSERT INTO " + targetParent + "(label,amount) VALUES('after',0)");
        await using var connection = tp.CreateConnection(target); await connection.OpenAsync(); await using var command = connection.Command("SELECT MAX(id) FROM " + targetParent); Assert.Equal(1001L, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }
}
