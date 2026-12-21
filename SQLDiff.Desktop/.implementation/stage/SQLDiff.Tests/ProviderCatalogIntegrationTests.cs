using Microsoft.Data.SqlClient;
using SQLDiff.Api.Models;
using SQLDiff.Api.Providers;
using SQLDiff.Api.Services;

namespace SQLDiff.Tests;

public sealed class ProviderCatalogIntegrationTests
{
    [SqlIntegrationFact]
    public async Task DiagramUsesVisibleMetadataWithoutRequiringDatabaseWidePrivilegesOrReadingRows()
    {
        string server = Environment.GetEnvironmentVariable("SQLDIFF_TEST_SERVER")!;
        string database = "SQLDiff_IT_Diagram_" + Guid.NewGuid().ToString("N");
        var config = new ConnectionConfig { Server = server, Database = "master", TrustServerCertificate = true };
        async Task Execute(string sql, string db)
        {
            var copy = new ConnectionConfig { Server = server, Database = db, TrustServerCertificate = true };
            await using var connection = new SqlConnection(copy.ToConnectionString()); await connection.OpenAsync(); await using var command = connection.CreateCommand(); command.CommandText = sql; await command.ExecuteNonQueryAsync();
        }
        await Execute("CREATE DATABASE [" + database + "]", "master");
        try
        {
            await Execute("""
                CREATE TABLE dbo.Parent(Id int PRIMARY KEY);
                CREATE TABLE dbo.Child(Id int PRIMARY KEY,ParentId int REFERENCES dbo.Parent(Id));
                CREATE USER DiagramSelectOnly WITHOUT LOGIN;
                GRANT SELECT ON OBJECT::dbo.Parent TO DiagramSelectOnly;
                GRANT SELECT ON OBJECT::dbo.Child TO DiagramSelectOnly;
                CREATE USER DiagramMetadataOnly WITHOUT LOGIN;
                GRANT VIEW DEFINITION TO DiagramMetadataOnly;
                DENY SELECT ON OBJECT::dbo.Parent TO DiagramMetadataOnly;
                DENY SELECT ON OBJECT::dbo.Child TO DiagramMetadataOnly;
                """, database);
            config.Database = database;
            foreach (string user in new[] { "DiagramSelectOnly", "DiagramMetadataOnly" })
            {
                await using var connection = new SqlConnection(config.ToConnectionString()); await connection.OpenAsync();
                await using (var impersonate = connection.CreateCommand()) { impersonate.CommandText = "EXECUTE AS USER='" + user + "'"; await impersonate.ExecuteNonQueryAsync(); }
                try
                {
                    if (user == "DiagramSelectOnly")
                    {
                        await using var permission = connection.CreateCommand(); permission.CommandText = "SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION')"; Assert.Equal(0, Convert.ToInt32(await permission.ExecuteScalarAsync()));
                    }
                    else
                    {
                        await using var rows = connection.CreateCommand(); rows.CommandText = "SELECT TOP(1) * FROM dbo.Parent";
                        var denied = await Assert.ThrowsAsync<SqlException>(async () => { await rows.ExecuteReaderAsync(); });
                        Assert.Equal("MetadataPermissionDenied", SchemaDiagramErrors.Describe(denied).Code);
                    }
                    var catalog = await DiagramCatalogReader.ReadOpenConnectionAsync("SqlServer", connection, CancellationToken.None);
                    var diagram = SchemaDiagramService.Build(catalog); Assert.Equal(2, diagram.Tables.Length); Assert.Single(diagram.Relationships);
                    if (user == "DiagramSelectOnly") Assert.Contains(diagram.Warnings, warning => warning.Contains("visible to this account"));
                }
                finally { await using var revert = connection.CreateCommand(); revert.CommandText = "REVERT"; await revert.ExecuteNonQueryAsync(); }
            }
        }
        finally { await Execute("ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "];", "master"); }
    }
    [SqlIntegrationFact]
    public async Task SqlCatalogPreservesIdentityComputedConstraintsAndForeignKeyOrder()
    {
        string server = Environment.GetEnvironmentVariable("SQLDIFF_TEST_SERVER")!;
        string database = "SQLDiff_IT_Provider_" + Guid.NewGuid().ToString("N");
        var master = new ConnectionConfig { Server = server, Database = "master", TrustServerCertificate = true };
        async Task Execute(string sql, string db)
        {
            master.Database = db; await using var c = new SqlConnection(master.ToConnectionString()); await c.OpenAsync(); await using var command = c.CreateCommand(); command.CommandText = sql; await command.ExecuteNonQueryAsync();
        }
        await Execute("CREATE DATABASE [" + database + "]", "master");
        try
        {
            await Execute("CREATE TABLE dbo.Parent (Id int IDENTITY(1,1) NOT NULL PRIMARY KEY, Name nvarchar(40), Computed AS UPPER(Name), CONSTRAINT CK_Name CHECK(LEN(Name)>0)); CREATE TABLE dbo.Child(Id int NOT NULL PRIMARY KEY,ParentId int REFERENCES dbo.Parent(Id)); CREATE INDEX IX_Child_ParentId ON dbo.Child(ParentId);", database);
            master.Database = database; var catalog = await new RelationalProvider("SqlServer").DiscoverAsync(master, CancellationToken.None);
            Assert.Equal(2, catalog.Tables.Count); var parent = catalog.Tables.Single(t => t.Name == "Parent");
            Assert.Equal("1", parent.Columns[0].IdentitySeed); Assert.Equal("1", parent.Columns[0].IdentityIncrement); Assert.Equal(40, parent.Columns[1].Length); Assert.NotNull(parent.Columns[2].Generated); Assert.Single(parent.Constraints);
            var child = catalog.Tables.Single(t => t.Name == "Child"); Assert.Equal("ParentId", child.ForeignKeys.Single().Columns.Single()); Assert.Equal("Parent", child.ForeignKeys.Single().ReferencedTable); Assert.Single(child.Indexes);
            var diagram = SchemaDiagramService.Build(catalog); Assert.Equal(2, diagram.Tables.Length); Assert.Single(diagram.Relationships); Assert.Equal("Parent", diagram.Relationships[0].TargetTable); Assert.True(diagram.Tables.Single(t => t.Name == "Child").Columns.Single(c => c.Name == "ParentId").IsForeignKey);
        }
        finally { await Execute("ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "];", "master"); }
    }
}
