using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Tests;

public class PreflightTests
{
    private static (DatabaseSchema Source, DatabaseSchema Target) Schemas()
    {
        var source = new DatabaseSchema();
        var target = new DatabaseSchema();
        source.Tables["[dbo].[Users]"] = new() { SchemaName = "dbo", TableName = "Users", Columns = [new() { ColumnName = "Code", DataType = "varchar", MaxLength = 10, IsNullable = false }] };
        target.Tables["[dbo].[Users]"] = new() { SchemaName = "dbo", TableName = "Users", Columns = [new() { ColumnName = "Code", DataType = "varchar", MaxLength = -1, IsNullable = true }] };
        return (source, target);
    }

    private static PreflightResult Run(DatabaseSchema source, DatabaseSchema target, Func<string, long> count) => PreflightService.Analyze(source, target, ["table_[dbo].[Users]"], SchemaComparer.Compare(source, target).Fingerprint, count);

    [Fact]
    public void NullsAndOversizedValuesBlockExecutionWithCounts()
    {
        var (source, target) = Schemas();
        var queries = new List<string>();
        var result = Run(source, target, sql => { queries.Add(sql); return 12; });
        Assert.False(result.CanExecute);
        Assert.Contains(queries, q => q.Contains("[Code] IS NULL"));
        Assert.Contains(queries, q => q.Contains("DATALENGTH([Code]) > 10"));
        Assert.Equal(2, result.Issues.Count(i => i.Severity == "Blocker" && i.AffectedRows == 12));
    }

    [Fact]
    public void EmptyChecksAllowExecution()
    {
        var (source, target) = Schemas();
        Assert.True(Run(source, target, _ => 0).CanExecute);
    }

    [Fact]
    public void StaleComparisonBlocksWithoutQueryingData()
    {
        var (source, target) = Schemas();
        var result = PreflightService.Analyze(source, target, ["table_[dbo].[Users]"], "stale", _ => throw new Exception("must not query"));
        Assert.False(result.CanExecute);
        Assert.Contains("changed since comparison", Assert.Single(result.Issues).Message);
    }

    [Fact]
    public void FailedDataCheckBlocksInsteadOfPassing()
    {
        var (source, target) = Schemas();
        Assert.False(Run(source, target, _ => throw new Exception("permission denied")).CanExecute);
    }

    [Fact]
    public void RequiredColumnWithoutDefaultBlocksOnPopulatedTable()
    {
        var (source, target) = Schemas();
        source.Tables.Values.First().Columns.Add(new() { ColumnName = "Required", DataType = "int" });
        Assert.Contains(Run(source, target, _ => 5).Issues, i => i.Severity == "Blocker" && i.Message.Contains("without a default"));
    }

    [Fact]
    public void UniqueKeyChecksDuplicateGroups()
    {
        var (source, target) = Schemas();
        source.Tables.Values.First().Indexes.Add(new() { IndexName = "UX_Code", IsUnique = true, Columns = ["Code"] });
        var result = Run(source, target, sql => sql.Contains("HAVING COUNT_BIG(*) > 1") ? 2 : 0);
        Assert.Contains(result.Issues, i => i.Message.Contains("Duplicate key") && i.AffectedRows == 2 && i.Severity == "Blocker");
    }

    [Fact]
    public void ForeignKeyChecksOrphansAndQuotesNames()
    {
        var (source, target) = Schemas();
        target.Tables["[dbo].[Parent]"] = new() { SchemaName = "dbo", TableName = "Parent", Columns = [new() { ColumnName = "Id", DataType = "int" }] };
        source.Tables.Values.First().ForeignKeys.Add(new() { KeyName = "FK_Parent", LocalColumns = ["Code"], ReferencedColumns = ["Id"], ReferencedSchema = "dbo", ReferencedTable = "Parent" });
        var result = Run(source, target, sql => sql.Contains("NOT EXISTS") ? 3 : 0);
        Assert.Contains(result.Issues, i => i.Message.Contains("Orphaned rows") && i.AffectedRows == 3);
        Assert.Equal("[a]]b]", DefaultConstraintScripts.Quote("a]b"));
    }
}
