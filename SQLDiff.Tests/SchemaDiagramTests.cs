using System.Text.Json;
using SQLDiff.Api.Providers;
using SQLDiff.Api.Services;
using System.Security.Authentication;
using Npgsql;

namespace SQLDiff.Tests;

public sealed class SchemaDiagramTests
{
    [Fact] public void DiagramErrorsIdentifyAuthenticationWithoutEchoingDriverMessages()
    {
        var error = SchemaDiagramErrors.Describe(new DiagramReadException(DiagramReadStage.Connection, new PostgresException("password=never-echo-driver-text", "ERROR", "ERROR", "28P01")));
        Assert.Equal("AuthenticationFailed", error.Code); Assert.Equal("28P01", error.DatabaseErrorCode); Assert.DoesNotContain("never-echo", JsonSerializer.Serialize(error));
    }
    [Fact] public void DiagramErrorsDistinguishTlsConfigurationTimeoutAndQueryStages()
    {
        Assert.Equal("TlsValidationFailed", SchemaDiagramErrors.Describe(new DiagramReadException(DiagramReadStage.Connection, new AuthenticationException("private TLS details"))).Code);
        Assert.Equal("ConnectionSettings", SchemaDiagramErrors.Describe(new DiagramReadException(DiagramReadStage.Configuration, new InvalidOperationException("private profile details"))).Code);
        Assert.Equal("MetadataTimeout", SchemaDiagramErrors.Describe(new DiagramReadException(DiagramReadStage.Columns, new TimeoutException("private query"))).Code);
        Assert.Equal("ConnectionFailed", SchemaDiagramErrors.Describe(new DiagramReadException(DiagramReadStage.Connection, new InvalidOperationException("private connection details"))).Code);
        var query = SchemaDiagramErrors.Describe(new DiagramReadException(DiagramReadStage.ForeignKeys, new InvalidOperationException("private SQL and credentials")));
        Assert.Equal("MetadataReadFailed", query.Code); Assert.Equal("ForeignKeys", query.Stage); Assert.DoesNotContain("private SQL", query.Message);
    }
    [Fact] public void ProviderMismatchAndPermissionErrorsHaveActionableSafeMessages()
    {
        Assert.Equal("ProviderMismatch", SchemaDiagramErrors.Describe(new DiagramReadException(DiagramReadStage.DatabaseInfo, new DiagramProviderMismatchException("MariaDb"))).Code);
        var permission = SchemaDiagramErrors.Describe(new DiagramReadException(DiagramReadStage.Tables, new PostgresException("private schema value", "ERROR", "ERROR", "42501")));
        Assert.Equal("MetadataPermissionDenied", permission.Code); Assert.DoesNotContain("private schema", permission.Message);
    }
    private static DbTable Table(string schema, string name) => new() {
        Schema = schema, Name = name, Columns = [new("Id", "int", "int", false, 1), new("TenantId", "int", "int", false, 2), new("ParentId", "int", "int", true, 3)], PrimaryKey = ["Id", "TenantId"] };
    [Fact] public void CompositeRelationshipsPreserveColumnPairsAndKeyFlags()
    {
        var parent = Table("app", "Parent"); var child = Table("app", "Child"); child.ForeignKeys.Add(new("FK_Composite", ["TenantId", "ParentId"], "app", "Parent", ["TenantId", "Id"], "NO ACTION", "CASCADE"));
        var graph = SchemaDiagramService.Build(new() { Provider = "SqlServer", Tables = [parent, child] });
        var edge = Assert.Single(graph.Relationships); Assert.Equal(new[] { "TenantId", "ParentId" }, edge.SourceColumns); Assert.Equal(new[] { "TenantId", "Id" }, edge.TargetColumns);
        Assert.Equal(graph.Tables.Single(t => t.Name == "Parent").Id, edge.TargetTableId);
        var columns = graph.Tables.Single(t => t.Name == "Child").Columns; Assert.True(columns[1].IsPrimaryKey); Assert.True(columns[1].IsForeignKey); Assert.True(columns[2].Nullable); Assert.Empty(graph.Warnings);
    }
    [Fact] public void IdentifierPunctuationAndMultipleSchemasCannotCollide()
    {
        var a = Table("a.b", "c"); var b = Table("a", "b.c"); a.ForeignKeys.Add(new("FK", ["ParentId"], "a", "b.c", ["Id"], "NO ACTION", "NO ACTION"));
        var graph = SchemaDiagramService.Build(new() { Tables = [a, b] }); Assert.NotEqual(graph.Tables[0].Id, graph.Tables[1].Id);
        Assert.Equal(graph.Tables.Single(t => t.Schema == "a").Id, graph.Relationships.Single().TargetTableId);
    }
    [Fact] public void SelfReferencesRemainDeclaredRelationships()
    {
        var t = Table("dbo", "Tree"); t.ForeignKeys.Add(new("FK_Tree", ["ParentId"], "dbo", "Tree", ["Id"], "NO ACTION", "NO ACTION"));
        var graph = SchemaDiagramService.Build(new() { Tables = [t] }); var edge = Assert.Single(graph.Relationships); Assert.Equal(edge.SourceTableId, edge.TargetTableId);
    }
    [Fact] public void InvisibleReferencedTablesAreReportedWithoutInventingNodes()
    {
        var t = Table("dbo", "Child"); t.ForeignKeys.Add(new("FK_Hidden", ["ParentId"], "hidden", "Parent", ["Id"], "NO ACTION", "NO ACTION"));
        var graph = SchemaDiagramService.Build(new() { Tables = [t] }); Assert.Single(graph.Tables); Assert.Null(graph.Relationships.Single().TargetTableId); Assert.Contains(graph.Warnings, w => w.Contains("outside the visible catalog"));
    }
    [Fact] public void InconsistentRelationshipMetadataDoesNotProduceMisleadingEdges()
    {
        var t = Table("dbo", "Child"); t.ForeignKeys.Add(new("FK_Broken", ["Missing"], "dbo", "Child", ["Id"], "NO ACTION", "NO ACTION"));
        var graph = SchemaDiagramService.Build(new() { Tables = [t] }); Assert.Empty(graph.Relationships); Assert.NotEmpty(graph.Warnings);
    }
    [Fact] public void DiagramProjectionExcludesRoutineBodiesAndDdl()
    {
        var t = Table("dbo", "Items"); t.CreateSql = "PRIVATE_DDL_MARKER";
        var graph = SchemaDiagramService.Build(new() { Tables = [t], CodeObjects = [new("dbo", "SecretRoutine", "Procedure", "PRIVATE_ROUTINE_MARKER")] });
        string json = JsonSerializer.Serialize(graph); Assert.DoesNotContain("PRIVATE_DDL_MARKER", json); Assert.DoesNotContain("PRIVATE_ROUTINE_MARKER", json); Assert.DoesNotContain("SecretRoutine", json);
    }
    [Fact] public void RelationshipsAreNeverGuessedFromColumnNames()
    {
        var graph = SchemaDiagramService.Build(new() { Tables = [Table("dbo", "Parent"), Table("dbo", "Child")] }); Assert.Empty(graph.Relationships);
    }
}
