using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SQLDiff.Api.Services;

public static class SqlBatchParser
{
    public static IReadOnlyList<string> Parse(string script)
    {
        var parser = new TSql170Parser(true);
        var fragment = parser.Parse(new StringReader(script), out var errors);
        if (errors.Count > 0) throw new InvalidOperationException("Invalid T-SQL: " + string.Join("; ", errors.Select(e => $"Line {e.Line}, column {e.Column}: {e.Message}")));
        if (fragment is not TSqlScript parsed) throw new InvalidOperationException("Expected a T-SQL script.");
        return parsed.Batches.Where(b => b.Statements.Count > 0)
            .Select(b => script.Substring(b.StartOffset, b.FragmentLength)).ToList();
    }
}
