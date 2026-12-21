using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Providers;

/// <summary>Conservative native-provider plans. Existing-table alterations are deliberately not synthesized.</summary>
public sealed class ProviderDeploymentService(ProviderRegistry providers, AuditStore audit)
{
    private sealed record Plan(DeploymentPlanRequest Request, DeploymentPlanResponse Response, string[] Commands, string[] ObjectKeys);
    private readonly ConcurrentDictionary<string, Plan> _plans = new();
    public async Task<DeploymentPlanResponse> GenerateAsync(DeploymentPlanRequest input, CancellationToken token)
    {
        foreach (var pair in _plans.Where(p => p.Value.Response.ExpiresAt <= DateTimeOffset.UtcNow)) _plans.TryRemove(pair.Key, out _);
        if (_plans.Count >= 8) throw new InvalidOperationException("Discard a pending provider plan before creating another.");
        var request = JsonSerializer.Deserialize<DeploymentPlanRequest>(JsonSerializer.Serialize(input))!;
        if (request.Source.Provider != request.Target.Provider) throw new InvalidOperationException("This plan requires matching providers.");
        request.Source = providers.Resolve(request.Source); request.Target = providers.Resolve(request.Target);
        var source = await providers.DiscoverAsync(request.Source, token); var target = await providers.DiscoverAsync(request.Target, token);
        if (source.Provider == ProviderIds.SqlServer)
        {
            if (!source.LimitedMetadata && !target.LimitedMetadata) throw new InvalidOperationException("Use DacFx deployment for SQL Server when VIEW DEFINITION is available.");
        }
        else if (source.Provider == ProviderIds.PostgreSql)
        {
            if (source.ExecutionSettings.GetValueOrDefault("standard_conforming_strings") != target.ExecutionSettings.GetValueOrDefault("standard_conforming_strings") || source.ExecutionSettings.GetValueOrDefault("client_encoding") != target.ExecutionSettings.GetValueOrDefault("client_encoding")) throw new InvalidOperationException("Source and target PostgreSQL string/encoding settings must match for native script execution.");
        }
        else if (source.ExecutionSettings.GetValueOrDefault("sql_mode") != target.ExecutionSettings.GetValueOrDefault("sql_mode")) throw new InvalidOperationException("Source and target SQL modes must match, including string escaping rules. Review server configuration before generating native DDL.");
        var comparison = ProviderRegistry.Compare(source, target);
        if (comparison.Fingerprint != request.ComparisonFingerprint) throw new InvalidOperationException("Schema changed. Compare again.");
        if (request.SelectedItemIds.Count == 0 || request.SelectedItemIds.Distinct().Count() != request.SelectedItemIds.Count) throw new InvalidOperationException("Select unique differences.");
        var items = request.SelectedItemIds
            .Select(id => comparison.DiffItems.SingleOrDefault(i => i.Id == id) ?? throw new InvalidOperationException("Unknown selected object."))
            .Where(i => i.Status != DiffStatus.Identical)
            .ToList();
        if (items.Count == 0)
            throw new InvalidOperationException("Select at least one difference to generate a deployment script.");
        if (source.Provider != ProviderIds.SqlServer && items.Any(i => i.Type != "Table" || i.Status != DiffStatus.OnlyInSource)) throw new InvalidOperationException("Automated native deployment currently supports new tables only. Existing-table changes, drops and database code require manual handling.");
        bool schemaScoped = source.Provider is ProviderIds.PostgreSql or ProviderIds.SqlServer;
        var newItems = items.Where(i => i.Type == "Table" && i.Status == DiffStatus.OnlyInSource).ToList();
        var diffItems = items.Where(i => i.Type == "Table" && i.Status == DiffStatus.Different).ToList();
        var dropItems = items.Where(i => i.Type == "Table" && i.Status == DiffStatus.OnlyInTarget).ToList();
        var codeItems = items.Where(i => i.Type != "Table").ToList();
        var tables = newItems.Select(i => source.Tables.Single(t => (schemaScoped ? t.Key : t.Name) == i.Name)).ToList();
        var diffTables = diffItems.Select(i => source.Tables.Single(t => t.Key == i.Name)).ToList();
        var dropTables = dropItems.Select(i => target.Tables.Single(t => (schemaScoped ? t.Key : t.Name) == i.Name)).ToList();
        if (source.Provider is ProviderIds.MySql or ProviderIds.MariaDb && target.ExecutionSettings.GetValueOrDefault("lower_case_table_names") != "0" && tables.Any(t => t.Name != t.Name.ToLowerInvariant())) throw new InvalidOperationException("Use lowercase source table names for this target's identifier-folding mode.");
        if (source.Provider != ProviderIds.SqlServer && (tables.Any(t => t.Unsupported.Count > 0) || diffTables.Any(t => t.Unsupported.Count > 0) || source.Unsupported.Count > 0 || target.Unsupported.Count > 0)) throw new InvalidOperationException("Selected tables or metadata privileges contain unsupported features. Review catalog assessment.");
        var sqlUnsupportedWarnings = source.Provider == ProviderIds.SqlServer
            ? tables.Concat(diffTables).SelectMany(t => t.Unsupported.Select(u => $"{t.Key}: {u}")).Distinct().ToArray()
            : [];
        var provider = providers.Get(source.Provider);
        var orderedTables = OrderTablesByDependencies(tables, source, target);
        var commands = new List<string>();
        if (source.Provider == ProviderIds.SqlServer)
        {
            foreach (var schema in orderedTables.Select(t => t.Schema).Where(s => !string.Equals(s, "dbo", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
                commands.Add($"IF SCHEMA_ID(N'{schema.Replace("'", "''")}') IS NULL EXEC(N'CREATE SCHEMA {provider.Quote(schema).Replace("'", "''")}');");
            foreach (var t in orderedTables) commands.Add(CatalogReader.BuildSqlTableCreateOnly(provider, t));
            foreach (var item in diffItems)
                if (!string.IsNullOrWhiteSpace(item.SyncScript)) commands.Add(item.SyncScript);
            if (dropTables.Count > 0)
            {
                var orderedDrops = OrderTablesByDependencies(dropTables, target, target).Reverse().ToList();
                var dropByName = dropItems.ToDictionary(i => i.Name, StringComparer.Ordinal);
                foreach (var dt in orderedDrops)
                {
                    if (dropByName.TryGetValue(dt.Key, out var dropItem) && !string.IsNullOrWhiteSpace(dropItem.SyncScript))
                        commands.Add(dropItem.SyncScript);
                }
            }
            foreach (var t in orderedTables)
                foreach (var fk in t.ForeignKeys)
                    commands.Add(CatalogReader.BuildSqlForeignKeyAdd(provider, t, fk));
            foreach (var code in codeItems)
            {
                if (code.Status == DiffStatus.OnlyInTarget)
                {
                    string objType = code.Type.Contains("VIEW", StringComparison.OrdinalIgnoreCase) ? "VIEW"
                        : code.Type.Contains("PROCEDURE", StringComparison.OrdinalIgnoreCase) ? "PROCEDURE"
                        : code.Type.Contains("TRIGGER", StringComparison.OrdinalIgnoreCase) ? "TRIGGER"
                        : "FUNCTION";
                    string qName = string.Join(".", code.Name.Split('.', 2).Select(provider.Quote));
                    commands.Add($"IF OBJECT_ID(N'{qName.Replace("'", "''")}') IS NOT NULL\n    DROP {objType} {qName};");
                }
                else if (!string.IsNullOrWhiteSpace(code.SourceDdl))
                {
                    commands.Add(System.Text.RegularExpressions.Regex.Replace(code.SourceDdl.TrimStart(), @"^CREATE\s+(?!OR\s+ALTER\b)(VIEW|PROC(?:EDURE)?|FUNCTION|TRIGGER)\b", "CREATE OR ALTER $1", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                }
            }
        }
        else if (source.Provider == ProviderIds.PostgreSql)
        {
            foreach (var schema in orderedTables.Select(t => t.Schema).Distinct()) commands.Add("CREATE SCHEMA IF NOT EXISTS " + provider.Quote(schema) + ";");
            foreach (var t in orderedTables)
            {
                if (t.Columns.Any(c => c.Collation is not (null or "default"))) throw new InvalidOperationException("Explicit column collations require manual review.");
                commands.Add(t.CreateSql);
            }
            foreach (var t in orderedTables) foreach (var fk in t.Constraints.Where(c => c.Kind == "f")) commands.Add("ALTER TABLE " + provider.Qualified(t) + " ADD CONSTRAINT " + provider.Quote(fk.Name) + " " + fk.Definition + ";");
        }
        else foreach (var t in orderedTables)
        {
            // SHOW CREATE names are unqualified. Bind them to the approved target database rather than the source database.
            commands.Add(t.CreateSql);
        }
        string body = string.Join("\n", commands);
        string script = WrapInTransaction(source.Provider, body);
        string warning = source.Provider == ProviderIds.SqlServer
            ? "Limited-metadata SQL Server mode: VIEW DEFINITION was not granted. CHECK/DEFAULT/computed expressions and views/routines/triggers are omitted. Review before executing."
            : provider.TransactionalDdl ? "DDL runs in a transaction." : "MySQL/MariaDB DDL commits implicitly. A failure can leave some new objects created; inspect audit history and target before retrying.";
        string rollbackScript = BuildSequencedRollbackScript(provider, source, target, orderedTables, diffTables, codeItems);
        var warnings = new List<string> { warning };
        warnings.AddRange(sqlUnsupportedWarnings);
        if (dropItems.Count > 0 || codeItems.Any(c => c.Status == DiffStatus.OnlyInTarget))
            warnings.Add("Selected script drops target-only objects. Review before executing.");
        var response = new DeploymentPlanResponse { PlanId = "native_" + Guid.NewGuid().ToString("N"), ConsolidatedScript = script, ScriptHash = DacComparisonEngine.Hash(script), ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15), IncludedItemIds = items.Select(i => i.Id).ToList(),
            RequiresRiskAcknowledgment = true, Message = "Review the immutable provider plan.", Warnings = warnings,
            RollbackScript = rollbackScript };
        var plan = new Plan(request, response, commands.ToArray(), orderedTables.Select(t => t.Key).ToArray());
        audit.Append(Event(plan, "PlanCreated", "Pending")); _plans[response.PlanId] = plan;
        return JsonSerializer.Deserialize<DeploymentPlanResponse>(JsonSerializer.Serialize(response))!;
    }
    private Plan Find(string id) => _plans.TryGetValue(id, out var p) && p.Response.ExpiresAt > DateTimeOffset.UtcNow ? p : throw new InvalidOperationException("Provider plan expired or was consumed.");
    public void Discard(string id) => _plans.TryRemove(id, out _);
    public async Task<PreflightResult> PreflightAsync(string id, CancellationToken token)
    {
        var p = Find(id); var comparison = await providers.CompareAsync(new() { Source = p.Request.Source, Target = p.Request.Target }, token);
        return comparison.Fingerprint != p.Request.ComparisonFingerprint ? new() { Issues = [new() { Severity = "Blocker", ObjectName = "Schema", Message = "Schema drift; regenerate the plan." }] } : new();
    }
    public async Task<ExecuteSyncResult> ExecuteAsync(ApprovedExecutionRequest request, CancellationToken token)
    {
        var p = Find(request.PlanId);
        if (request.IsRollback || !request.AcknowledgeRisk || request.TargetDatabaseConfirmation != p.Request.Target.Database || request.ScriptHash != p.Response.ScriptHash || request.Script != p.Response.ConsolidatedScript)
            throw new InvalidOperationException("Approve the exact script, target database and provider risks.");
        if (!_plans.TryRemove(request.PlanId, out _)) throw new InvalidOperationException("Plan already consumed.");
        var provider = providers.Get(p.Request.Target.Provider);
        audit.EnsureReadyForTarget(ProviderRegistry.Identity(p.Request.Target), p.Request.Target.Database);
        await using var connection = provider.CreateConnection(p.Request.Target); await connection.OpenAsync(token);
        DbTransaction? transaction = null; bool locked = false; bool started = false;
        string lockName = "SQLDiff_" + p.Request.Target.Database;
        try
        {
            if (provider.TransactionalDdl)
            {
                transaction = await connection.BeginTransactionAsync(token);
                if (provider.Id == ProviderIds.SqlServer)
                {
                    await using var cmd = connection.Command("DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource=N'SQLDiff.Deployment', @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=0; SELECT @r;", transaction);
                    if (Convert.ToInt32(await cmd.ExecuteScalarAsync(token)) < 0)
                        throw new InvalidOperationException("Another SQLDiff deployment is already running against this database.");
                }
                else
                {
                    await using var cmd = connection.Command("SELECT pg_advisory_xact_lock(hashtextextended(current_database() || ':SQLDiff.Deployment',0))", transaction);
                    await cmd.ExecuteNonQueryAsync(token);
                }
            }
            else
            {
                await using var cmd = connection.Command("SELECT GET_LOCK(@name,0)", null, ("@name", lockName));
                locked = Convert.ToInt32(await cmd.ExecuteScalarAsync(token)) == 1;
                if (!locked) throw new InvalidOperationException("Another operation owns the target deployment lock.");
            }
            var current = await providers.CompareAsync(new() { Source = p.Request.Source, Target = p.Request.Target }, token);
            if (current.Fingerprint != p.Request.ComparisonFingerprint) throw new InvalidOperationException("Schema drift; generate another plan.");
            audit.Append(Event(p, "DeploymentStarted", "Running")); started = true;
            foreach (string sql in p.Commands) { await using var command = connection.Command(sql, transaction); await command.ExecuteNonQueryAsync(token); }
            if (transaction != null) await transaction.CommitAsync(token);
            var after = await providers.CompareAsync(new() { Source = p.Request.Source, Target = p.Request.Target }, token);
            var originalUnselected = current.DiffItems.Where(i => !p.Response.IncludedItemIds.Contains(i.Id)).Select(i => JsonSerializer.Serialize(i)).Order().ToArray();
            var afterUnselected = after.DiffItems.Where(i => !p.Response.IncludedItemIds.Contains(i.Id)).Select(i => JsonSerializer.Serialize(i)).Order().ToArray();
            if (after.DiffItems.Any(i => p.Response.IncludedItemIds.Contains(i.Id)) || !originalUnselected.SequenceEqual(afterUnselected)) throw new InvalidOperationException("Post-deployment verification failed. Inspect target state.");
            audit.Append(Event(p, "DeploymentVerified", "Succeeded"));
            return new() { Success = true, Message = "Provider deployment verified." };
        }
        catch
        {
            if (transaction != null) { try { await transaction.RollbackAsync(CancellationToken.None); } catch { } }
            if (started) audit.Append(Event(p, "DeploymentInterrupted", "FailedReviewRequired"));
            throw new InvalidOperationException("Provider deployment did not complete. Inspect audit history and target state before retrying.");
        }
        finally
        {
            if (transaction != null) await transaction.DisposeAsync();
            if (locked) { await using var release = connection.Command("SELECT RELEASE_LOCK(@name)", null, ("@name", lockName)); await release.ExecuteNonQueryAsync(CancellationToken.None); }
        }
    }
    public static IReadOnlyList<DbTable> OrderTablesByDependencies(IReadOnlyList<DbTable> tables, DbCatalog source, DbCatalog target)
    {
        bool schemaScoped = source.Provider is ProviderIds.PostgreSql or ProviderIds.SqlServer;
        static string TableId(string schema, string name, bool scoped) => scoped ? schema + "." + name : name;

        var selectedById = tables.ToDictionary(t => TableId(t.Schema, t.Name, schemaScoped), StringComparer.Ordinal);
        var dependents = selectedById.Keys.ToDictionary(k => k, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var inDegree = selectedById.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);

        foreach (var table in tables)
        {
            string childId = TableId(table.Schema, table.Name, schemaScoped);
            foreach (var fk in table.ForeignKeys)
            {
                string refSchema = !schemaScoped && fk.ReferencedSchema == source.Database ? target.Database : fk.ReferencedSchema;
                string parentId = schemaScoped ? refSchema + "." + fk.ReferencedTable : fk.ReferencedTable;
                bool inSelected = selectedById.ContainsKey(parentId) && (schemaScoped || refSchema == target.Database);
                bool inTarget = target.Tables.Any(x => x.Schema == refSchema && x.Name == fk.ReferencedTable);
                if (!inSelected && !inTarget)
                    throw new InvalidOperationException("Deploy referenced tables first. Foreign-key dependencies must exist in the target or be included in this plan.");
                if (inSelected && parentId != childId && dependents[parentId].Add(childId))
                    inDegree[childId]++;
            }
        }

        var ready = new SortedSet<string>(inDegree.Where(p => p.Value == 0).Select(p => p.Key), StringComparer.Ordinal);
        var ordered = new List<DbTable>(tables.Count);
        while (ready.Count > 0)
        {
            string current = ready.Min!;
            ready.Remove(current);
            ordered.Add(selectedById[current]);
            foreach (string dep in dependents[current])
                if (--inDegree[dep] == 0) ready.Add(dep);
        }

        if (ordered.Count != tables.Count)
        {
            if (!schemaScoped)
                throw new InvalidOperationException("Circular foreign-key dependencies among selected tables cannot be ordered for MySQL/MariaDB CREATE TABLE statements.");
            foreach (var remaining in tables.Where(t => !ordered.Contains(t)).OrderBy(t => t.Key, StringComparer.Ordinal))
                ordered.Add(remaining);
        }

        return ordered;
    }

    public static string BuildSequencedRollbackScript(
        IDatabaseProvider provider,
        DbCatalog source,
        DbCatalog target,
        IReadOnlyList<DbTable> orderedNewTables,
        IReadOnlyList<DbTable> modifiedSourceTables,
        IReadOnlyList<DiffItem> codeItems)
    {
        var header = new List<string>
        {
            $"-- Rollback script for generated objects only (target: {target.Database}).",
            "-- WARNING: Dropping newly created tables or columns does not restore data added after deployment. Review before executing."
        };
        var lines = new List<string>();

        if (source.Provider == ProviderIds.SqlServer)
        {
            foreach (var code in codeItems)
            {
                if (code.Status == DiffStatus.OnlyInSource)
                {
                    string objType = code.Type.Contains("VIEW", StringComparison.OrdinalIgnoreCase) ? "VIEW"
                        : code.Type.Contains("PROCEDURE", StringComparison.OrdinalIgnoreCase) ? "PROCEDURE"
                        : code.Type.Contains("TRIGGER", StringComparison.OrdinalIgnoreCase) ? "TRIGGER"
                        : "FUNCTION";
                    string qName = string.Join(".", code.Name.Split('.', 2).Select(provider.Quote));
                    lines.Add($"IF OBJECT_ID(N'{qName.Replace("'", "''")}') IS NOT NULL\n    DROP {objType} {qName};");
                }
                else if (code.Status == DiffStatus.Different && !string.IsNullOrWhiteSpace(code.TargetDdl))
                {
                    lines.Add(System.Text.RegularExpressions.Regex.Replace(code.TargetDdl.TrimStart(), @"^CREATE\s+(?!OR\s+ALTER\b)(VIEW|PROC(?:EDURE)?|FUNCTION|TRIGGER)\b", "CREATE OR ALTER $1", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                }
            }

            foreach (var t in orderedNewTables.Reverse())
            {
                string qTable = provider.Qualified(t);
                string tLit = qTable.Replace("'", "''");
                foreach (var fk in t.ForeignKeys)
                    lines.Add($"IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'{fk.Name.Replace("'", "''")}' AND parent_object_id = OBJECT_ID(N'{tLit}'))\n    ALTER TABLE {qTable} DROP CONSTRAINT {provider.Quote(fk.Name)};");
            }

            foreach (var srcTable in modifiedSourceTables)
            {
                var tgtTable = target.Tables.SingleOrDefault(t => t.Key == srcTable.Key);
                if (tgtTable == null) continue;
                var dummyReasons = new List<string>();
                string revert = ProviderRegistry.BuildSqlServerTableAlterScript(provider, tgtTable, srcTable, dummyReasons);
                if (!string.IsNullOrWhiteSpace(revert))
                    lines.Add(revert);
            }

            foreach (var t in orderedNewTables.Reverse())
            {
                string qTable = provider.Qualified(t);
                lines.Add($"IF OBJECT_ID(N'{qTable.Replace("'", "''")}', N'U') IS NOT NULL\n    DROP TABLE {qTable};");
            }
        }
        else
        {
            foreach (var t in orderedNewTables.Reverse())
                lines.Add($"DROP TABLE IF EXISTS {(source.Provider == ProviderIds.PostgreSql ? provider.Qualified(t) : provider.Quote(t.Name))};");
        }

        string body = WrapInTransaction(source.Provider, string.Join("\n", lines));
        return string.IsNullOrWhiteSpace(body)
            ? string.Join("\n", header)
            : string.Join("\n", header) + "\n" + body;
    }

    public static string WrapInTransaction(string providerId, string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return body;
        return providerId switch
        {
            ProviderIds.SqlServer => $"SET XACT_ABORT ON;\nBEGIN TRANSACTION;\n{body}\nCOMMIT TRANSACTION;",
            ProviderIds.PostgreSql => $"BEGIN;\n{body}\nCOMMIT;",
            _ => body
        };
    }

    private static AuditEvent Event(Plan p, string action, string outcome) => new(p.Response.PlanId, action, ProviderRegistry.Identity(p.Request.Target), p.Request.Target.Database, p.Response.ScriptHash, p.ObjectKeys, false, outcome);
}