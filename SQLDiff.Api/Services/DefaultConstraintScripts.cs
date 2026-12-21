using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services;

public static class DefaultConstraintScripts
{
    public static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";
    private static string Literal(string value) => "N'" + value.Replace("'", "''") + "'";

    public static string Replace(TableSchema table, ColumnSchema column, string? definition)
    {
        var fullName = Quote(table.SchemaName) + "." + Quote(table.TableName);
        // Separate scope allows several default changes in one SQL batch; resolve system-generated names.
        var variable = "@dc_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fullName + ":" + column.ColumnName)))[..16];
        return $"DECLARE {variable} sysname;\n" +
            $"SELECT {variable} = dc.name FROM sys.default_constraints dc INNER JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id WHERE dc.parent_object_id = OBJECT_ID({Literal(fullName)}) AND c.name = {Literal(column.ColumnName)};\n" +
            $"IF {variable} IS NOT NULL EXEC(N'ALTER TABLE {fullName.Replace("'", "''")} DROP CONSTRAINT ' + QUOTENAME({variable}));\n" +
            (string.IsNullOrWhiteSpace(definition) ? "" : $"ALTER TABLE {fullName} ADD DEFAULT {definition} FOR {Quote(column.ColumnName)};");
    }
}
