using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Tests;

public class ComparisonAccuracyTests
{
    [Theory]
    [InlineData("SELECT 'Active'", "SELECT 'active'")]
    [InlineData("SELECT 'a  b'", "SELECT 'a b'")]
    [InlineData("SELECT 'it''s A'", "SELECT 'it''s a'")]
    [InlineData("SELECT [CaseSensitive]", "SELECT [casesensitive]")]
    [InlineData("SELECT 1 >= 2", "SELECT 1 > = 2")]
    public void MeaningfulTextIsPreserved(string source, string target) =>
        Assert.NotEqual(SqlDefinitionNormalizer.Normalize(source), SqlDefinitionNormalizer.Normalize(target));

    [Theory]
    [InlineData("SELECT 1+2", "SELECT 1 + 2")]
    [InlineData("SELECT /* comment /* nested */ end */ 1", "SELECT 1")]
    [InlineData("SELECT -- line comment\n 'Keep -- this'", "SELECT 'Keep -- this'")]
    public void FormattingAndCommentsCanBeIgnored(string source, string target) =>
        Assert.Equal(SqlDefinitionNormalizer.Normalize(source), SqlDefinitionNormalizer.Normalize(target));

    [Fact]
    public void DefaultOnlyChangeGeneratesForwardAndInverseConstraintChanges()
    {
        var source = Schema("(1)");
        var target = Schema("(0)");
        var result = SchemaComparer.Compare(source, target);
        var item = Assert.Single(result.DiffItems);
        Assert.Equal(DiffStatus.Different, item.Status);
        Assert.Contains("ADD DEFAULT (1) FOR [Value]", item.SyncScript);
        Assert.Contains("ADD DEFAULT (0) FOR [Value]", item.RollbackScript);
        Assert.DoesNotContain("ALTER COLUMN", item.SyncScript);
        Assert.Equal(result.Fingerprint, SchemaComparer.Compare(source, target).Fingerprint);
    }

    [Fact]
    public void RemovingDefaultDropsConstraintWithoutAddingReplacement()
    {
        var item = Assert.Single(SchemaComparer.Compare(Schema(null), Schema("(0)")).DiffItems);
        Assert.Contains("sys.default_constraints", item.SyncScript);
        Assert.DoesNotContain("ADD DEFAULT", item.SyncScript);
        Assert.Contains("ADD DEFAULT (0)", item.RollbackScript);
    }

    [Fact]
    public void AddedColumnIncludesDefaultAndRollbackRemovesItFirst()
    {
        var source = Schema("(1)");
        var target = Schema(null);
        target.Tables["[dbo].[Settings]"].Columns.Clear();
        var item = Assert.Single(SchemaComparer.Compare(source, target).DiffItems);
        Assert.Contains("ADD [Value] int NOT NULL DEFAULT (1)", item.SyncScript);
        Assert.True(item.RollbackScript.IndexOf("DROP CONSTRAINT", StringComparison.Ordinal) < item.RollbackScript.IndexOf("DROP COLUMN", StringComparison.Ordinal));
    }

    [Fact]
    public void MaxToFiniteLengthIsHighRisk()
    {
        var source = Schema(null);
        var target = Schema(null);
        source.Tables.Values.First().Columns[0].DataType = target.Tables.Values.First().Columns[0].DataType = "varchar";
        source.Tables.Values.First().Columns[0].MaxLength = 10;
        target.Tables.Values.First().Columns[0].MaxLength = -1;
        Assert.Equal(RiskLevel.High, Assert.Single(SchemaComparer.Compare(source, target).DiffItems).RiskLevel);
    }

    [Fact]
    public void CreateOrAlterIsNotDuplicated()
    {
        var source = new DatabaseSchema();
        source.Routines["[dbo].[P]"] = new() { SchemaName = "dbo", RoutineName = "P", RoutineType = "PROCEDURE", Definition = "CREATE OR ALTER PROCEDURE [dbo].[P] AS SELECT 'A';" };
        var item = Assert.Single(SchemaComparer.Compare(source, new()).DiffItems);
        Assert.DoesNotContain("OR ALTER OR ALTER", item.SyncScript);
    }

    private static DatabaseSchema Schema(string? defaultValue)
    {
        var schema = new DatabaseSchema();
        schema.Tables["[dbo].[Settings]"] = new TableSchema { SchemaName = "dbo", TableName = "Settings", Columns = [new() { ColumnName = "Value", DataType = "int", DefaultValue = defaultValue }] };
        return schema;
    }
}
