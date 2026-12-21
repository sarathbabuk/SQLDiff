using System.Text;

namespace SQLDiff.Api.Services;

/// <summary>Ignores formatting between tokens, preserving quoted text and identifiers verbatim.</summary>
public static class SqlDefinitionNormalizer
{
    public static string Normalize(string? sql)
    {
        if (string.IsNullOrEmpty(sql)) return "";
        var tokens = new List<string>();
        for (int i = 0; i < sql.Length;)
        {
            char c = sql[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n' && sql[i] != '\r') i++;
                continue;
            }
            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i += 2;
                int depth = 1;
                while (i < sql.Length && depth > 0)
                {
                    if (i + 1 < sql.Length && sql[i] == '/' && sql[i + 1] == '*') { depth++; i += 2; }
                    else if (i + 1 < sql.Length && sql[i] == '*' && sql[i + 1] == '/') { depth--; i += 2; }
                    else i++;
                }
                if (depth != 0) tokens.Add("<unterminated-comment>");
                continue;
            }
            int start = i++;
            if (c is '\'' or '"' or '[')
            {
                char end = c == '[' ? ']' : c;
                while (i < sql.Length)
                {
                    if (sql[i++] != end) continue;
                    if (i < sql.Length && sql[i] == end) { i++; continue; }
                    break;
                }
            }
            else if (char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$')
            {
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '@' or '#' or '$')) i++;
            }
            else if (i < sql.Length && new[] { ">=", "<=", "<>", "!=", "!<", "!>", "+=", "-=", "*=", "/=", "%=", "&=", "^=", "|=", "::", "||" }.Contains(sql[start..(i + 1)])) i++;
            // Preserve case conservatively: identifiers may use a case-sensitive collation.
            tokens.Add(sql[start..i]);
        }
        // Length prefixes avoid accidental collisions between token boundaries.
        var result = new StringBuilder();
        foreach (var token in tokens) result.Append(token.Length).Append(':').Append(token);
        return result.ToString();
    }
}
