using Microsoft.Data.SqlClient;
using SQLDiff.Api.Models;
using SQLDiff.Api.Providers;

namespace SQLDiff.Tests;

public sealed class ProviderCatalogIntegrationTests
{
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
        }
        finally { await Execute("ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "];", "master"); }
    }
}
