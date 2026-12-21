using System.Text;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.Dac.Model;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services;

/// <summary>
/// Reorders contiguous CREATE TABLE units in a DacFx deployment script so primary-key (referenced)
/// tables appear before foreign-key (referencing) tables while preserving transactional guards.
/// </summary>
public static partial class SqlScriptDependencySequencer
{
    private sealed record Batch(string Text, string Separator);

    [GeneratedRegex(@"^\s*GO(?:\s+\d+)?\s*(?:\r?\n|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex GoSeparatorRegex();

    [GeneratedRegex(@"^\s*PRINT\s+N'Creating\s+Table\s+(?<table>(?:\[[^\]]+\]|[^\.\s]+)\.(?:\[[^\]]+\]|[^\.\s]+))\.\.\.'\s*;?\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PrintCreateTableRegex();

    [GeneratedRegex(@"^\s*CREATE\s+TABLE\s+(?<table>(?:\[[^\]]+\]|[^\(\s]+)\.(?:\[[^\]]+\]|[^\(\s]+))\s*\(", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex CreateTableRegex();

    [GeneratedRegex(@"^\s*IF\s+@@ERROR\s*<>\s*0\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ErrorGuardRegex();

    public static string SequenceCreateTables(string script, TSqlModel sourceModel)
    {
        if (string.IsNullOrWhiteSpace(script)) return script;
        var dependencies = ExtractForeignKeyDependencies(sourceModel);
        return SequenceCreateTables(script, dependencies);
    }

    internal static IReadOnlyDictionary<string, HashSet<string>> ExtractForeignKeyDependencies(TSqlModel sourceModel)
    {
        var deps = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var fk in sourceModel.GetObjects(DacQueryScopes.UserDefined, ModelSchema.ForeignKeyConstraint))
        {
            var child = fk.GetParent();
            if (child == null) continue;
            string childName = NormalizeName(child.Name.ToString());
            foreach (var parent in fk.GetReferenced(ForeignKeyConstraint.ForeignTable))
            {
                string parentName = NormalizeName(parent.Name.ToString());
                if (string.Equals(childName, parentName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!deps.TryGetValue(childName, out var parents))
                {
                    parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    deps[childName] = parents;
                }
                parents.Add(parentName);
            }
        }
        return deps;
    }

    internal static string SequenceCreateTables(string script, IReadOnlyDictionary<string, HashSet<string>> childToParents)
    {
        if (string.IsNullOrWhiteSpace(script) || childToParents.Count == 0) return script;

        var batches = SplitBatches(script);
        if (batches.Count == 0) return script;

        var slots = new List<int>();
        var units = new List<(string TableName, List<Batch> Batches)>();
        var output = new List<object>(); // either Batch or int (slot placeholder index)

        int i = 0;
        while (i < batches.Count)
        {
            // Match optional PRINT N'Creating Table ...' + CREATE TABLE ... + optional IF @@ERROR <> 0 guard
            int start = i;
            string? printedTable = null;
            var printMatch = PrintCreateTableRegex().Match(batches[i].Text.Trim());
            if (printMatch.Success && i + 1 < batches.Count)
            {
                printedTable = NormalizeName(printMatch.Groups["table"].Value);
                i++;
            }

            var createMatch = CreateTableRegex().Match(batches[i].Text);
            if (createMatch.Success)
            {
                string tableName = NormalizeName(createMatch.Groups["table"].Value);
                if (printedTable == null || string.Equals(printedTable, tableName, StringComparison.OrdinalIgnoreCase))
                {
                    int end = i + 1;
                    if (end < batches.Count && ErrorGuardRegex().IsMatch(batches[end].Text))
                        end++;

                    var unitBatches = batches.GetRange(start, end - start);
                    int slotIndex = units.Count;
                    slots.Add(output.Count);
                    units.Add((tableName, unitBatches));
                    output.Add(slotIndex);
                    i = end;
                    continue;
                }
            }

            // Not a CREATE TABLE unit; emit starting batch verbatim
            output.Add(batches[start]);
            i = start + 1;
        }

        if (units.Count <= 1) return script;

        var orderedIndices = TopologicalOrder(units.Select(u => u.TableName).ToList(), childToParents);
        var sb = new StringBuilder(script.Length);
        int nextSlot = 0;
        foreach (var item in output)
        {
            if (item is Batch batch)
            {
                sb.Append(batch.Text);
                sb.Append(batch.Separator);
            }
            else
            {
                var unit = units[orderedIndices[nextSlot++]];
                foreach (var b in unit.Batches)
                {
                    sb.Append(b.Text);
                    sb.Append(b.Separator);
                }
            }
        }
        return sb.ToString();
    }

    private static List<int> TopologicalOrder(IReadOnlyList<string> tableNames, IReadOnlyDictionary<string, HashSet<string>> childToParents)
    {
        // Map unique table names to unit indices (preserve original order for duplicate names if any)
        var nameToIndices = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int idx = 0; idx < tableNames.Count; idx++)
        {
            if (!nameToIndices.TryGetValue(tableNames[idx], out var list))
            {
                list = new List<int>();
                nameToIndices[tableNames[idx]] = list;
            }
            list.Add(idx);
        }

        int n = tableNames.Count;
        var dependents = Enumerable.Range(0, n).Select(_ => new HashSet<int>()).ToArray();
        var inDegree = new int[n];

        for (int childIdx = 0; childIdx < n; childIdx++)
        {
            if (!childToParents.TryGetValue(tableNames[childIdx], out var parents)) continue;
            foreach (var parentName in parents)
            {
                if (!nameToIndices.TryGetValue(parentName, out var parentIndices)) continue;
                foreach (int parentIdx in parentIndices)
                {
                    if (parentIdx != childIdx && dependents[parentIdx].Add(childIdx))
                        inDegree[childIdx]++;
                }
            }
        }

        var ready = new SortedSet<int>(Comparer<int>.Create((a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(tableNames[a], tableNames[b]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        }));

        for (int idx = 0; idx < n; idx++)
            if (inDegree[idx] == 0) ready.Add(idx);

        var ordered = new List<int>(n);
        var visited = new bool[n];
        while (ordered.Count < n)
        {
            if (ready.Count == 0)
            {
                // Break cycles deterministically (DacFx defers FKs to ALTER TABLE, so cycles are safe)
                int fallback = Enumerable.Range(0, n)
                    .Where(idx => !visited[idx])
                    .OrderBy(idx => inDegree[idx])
                    .ThenBy(idx => tableNames[idx], StringComparer.OrdinalIgnoreCase)
                    .First();
                ready.Add(fallback);
            }

            int current = ready.Min;
            ready.Remove(current);
            visited[current] = true;
            ordered.Add(current);

            foreach (int dep in dependents[current])
            {
                if (!visited[dep] && --inDegree[dep] <= 0)
                    ready.Add(dep);
            }
        }

        return ordered;
    }

    private static List<Batch> SplitBatches(string script)
    {
        var matches = GoSeparatorRegex().Matches(script);
        var batches = new List<Batch>(matches.Count + 1);
        int pos = 0;
        foreach (Match match in matches)
        {
            batches.Add(new Batch(script[pos..match.Index], match.Value));
            pos = match.Index + match.Length;
        }
        if (pos < script.Length)
            batches.Add(new Batch(script[pos..], ""));
        return batches;
    }

    internal static string NormalizeName(string name)
    {
        var parts = name.Split('.', 2);
        static string Unquote(string part)
        {
            part = part.Trim();
            if (part.Length >= 2 && part[0] == '[' && part[^1] == ']')
                return part[1..^1].Replace("]]", "]");
            return part;
        }
        return parts.Length == 2 ? Unquote(parts[0]) + "." + Unquote(parts[1]) : Unquote(name);
    }

    public static string BuildDacRollbackScript(DacComparisonContext context, IReadOnlyCollection<string> includedIds, string targetDatabase)
    {
        var included = context.Comparison.DiffItems.Where(i => includedIds.Contains(i.Id)).ToList();
        var lines = new List<string>
        {
            $"-- Rollback script for generated objects only (target: {targetDatabase}).",
            "-- WARNING: Dropping newly created tables or objects does not restore data added after deployment. Review before executing."
        };

        foreach (var item in included.Where(i => i.Status == DiffStatus.OnlyInSource && i.Type != "Table"))
        {
            string? dropType = item.Type switch
            {
                "View" => "VIEW",
                "Stored Procedure" => "PROCEDURE",
                "ScalarFunction" or "TableValuedFunction" or "Function" => "FUNCTION",
                "DmlTrigger" or "Trigger" => "TRIGGER",
                "Sequence" => "SEQUENCE",
                _ => null
            };
            if (dropType != null)
                lines.Add($"IF OBJECT_ID(N'{item.Name.Replace("'", "''")}') IS NOT NULL\n    DROP {dropType} {item.Name};");
        }

        var newTables = included.Where(i => i.Status == DiffStatus.OnlyInSource && i.Type == "Table").ToList();
        if (newTables.Count > 0)
        {
            var deps = ExtractForeignKeyDependencies(context.Result.SourceModel);
            var normalized = newTables.Select(t => NormalizeName(t.Name)).ToList();
            var order = TopologicalOrder(normalized, deps);
            order.Reverse();
            foreach (int idx in order)
            {
                string tableName = newTables[idx].Name;
                lines.Add($"IF OBJECT_ID(N'{tableName.Replace("'", "''")}', N'U') IS NOT NULL\n    DROP TABLE {tableName};");
            }
        }

        foreach (var item in included.Where(i => i.Status == DiffStatus.Different && i.Type is "View" or "Stored Procedure" or "ScalarFunction" or "TableValuedFunction" or "Function" or "DmlTrigger" or "Trigger" && !string.IsNullOrWhiteSpace(i.TargetDdl)))
        {
            lines.Add(Regex.Replace(item.TargetDdl.TrimStart(), @"^CREATE\s+(?!OR\s+ALTER\b)(VIEW|PROC(?:EDURE)?|FUNCTION|TRIGGER)\b", "CREATE OR ALTER $1", RegexOptions.IgnoreCase));
        }

        foreach (var item in included.Where(i => i.Type == "Table" && i.Status is DiffStatus.Different or DiffStatus.OnlyInTarget))
        {
            lines.Add($"-- Review manual recovery for modified/dropped table {item.Name} (preserve existing data / restore from backup).");
        }

        return string.Join("\n", lines);
    }
}
