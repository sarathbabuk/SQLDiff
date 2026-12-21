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
        if (request.Source.Provider == ProviderIds.SqlServer || request.Source.Provider != request.Target.Provider) throw new InvalidOperationException("This plan requires matching native providers.");
        request.Source = providers.Resolve(request.Source); request.Target = providers.Resolve(request.Target);
        var source = await providers.DiscoverAsync(request.Source, token); var target = await providers.DiscoverAsync(request.Target, token);
        if (source.Provider == ProviderIds.PostgreSql)
        {
            if (source.ExecutionSettings.GetValueOrDefault("standard_conforming_strings") != target.ExecutionSettings.GetValueOrDefault("standard_conforming_strings") || source.ExecutionSettings.GetValueOrDefault("client_encoding") != target.ExecutionSettings.GetValueOrDefault("client_encoding")) throw new InvalidOperationException("Source and target PostgreSQL string/encoding settings must match for native script execution.");
        }
        else if (source.ExecutionSettings.GetValueOrDefault("sql_mode") != target.ExecutionSettings.GetValueOrDefault("sql_mode")) throw new InvalidOperationException("Source and target SQL modes must match, including string escaping rules. Review server configuration before generating native DDL.");
        var comparison = ProviderRegistry.Compare(source, target);
        if (comparison.Fingerprint != request.ComparisonFingerprint) throw new InvalidOperationException("Schema changed. Compare again.");
        if (request.SelectedItemIds.Count == 0 || request.SelectedItemIds.Distinct().Count() != request.SelectedItemIds.Count) throw new InvalidOperationException("Select unique differences.");
        var items = request.SelectedItemIds.Select(id => comparison.DiffItems.SingleOrDefault(i => i.Id == id) ?? throw new InvalidOperationException("Unknown selected object.")).ToList();
        if (items.Any(i => i.Type != "Table" || i.Status != DiffStatus.OnlyInSource)) throw new InvalidOperationException("Automated native deployment currently supports new tables only. Existing-table changes, drops and database code require manual handling.");
        var tables = items.Select(i => source.Tables.Single(t => (source.Provider == ProviderIds.PostgreSql ? t.Key : t.Name) == i.Name)).ToList();
        if (source.Provider != ProviderIds.PostgreSql && target.ExecutionSettings.GetValueOrDefault("lower_case_table_names") != "0" && tables.Any(t => t.Name != t.Name.ToLowerInvariant())) throw new InvalidOperationException("Use lowercase source table names for this target's identifier-folding mode.");
        if (tables.Any(t => t.Unsupported.Count > 0) || source.Unsupported.Count > 0 || target.Unsupported.Count > 0) throw new InvalidOperationException("Selected tables or metadata privileges contain unsupported features. Review catalog assessment.");
        var provider = providers.Get(source.Provider);
        // MySQL CREATE TABLE embeds FK clauses. Require dependencies already present to avoid partial ordering failures.
        if (source.Provider != ProviderIds.PostgreSql && tables.Any(t => t.ForeignKeys.Any(f => !target.Tables.Any(x => x.Schema == (f.ReferencedSchema == source.Database ? target.Database : f.ReferencedSchema) && x.Name == f.ReferencedTable))))
            throw new InvalidOperationException("Deploy referenced tables first. Foreign-key dependencies must already exist in the target.");
        var commands = new List<string>();
        if (source.Provider == ProviderIds.PostgreSql)
        {
            foreach (var schema in tables.Select(t => t.Schema).Distinct()) commands.Add("CREATE SCHEMA IF NOT EXISTS " + provider.Quote(schema) + ";");
            foreach (var t in tables)
            {
                if (t.Columns.Any(c => c.Collation is not (null or "default"))) throw new InvalidOperationException("Explicit column collations require manual review.");
                commands.Add(t.CreateSql);
            }
            foreach (var t in tables) foreach (var fk in t.Constraints.Where(c => c.Kind == "f")) commands.Add("ALTER TABLE " + provider.Qualified(t) + " ADD CONSTRAINT " + provider.Quote(fk.Name) + " " + fk.Definition + ";");
        }
        else foreach (var t in tables)
        {
            // SHOW CREATE names are unqualified. Bind them to the approved target database rather than the source database.
            commands.Add(t.CreateSql);
        }
        string script = string.Join("\n", commands);
        var response = new DeploymentPlanResponse { PlanId = "native_" + Guid.NewGuid().ToString("N"), ConsolidatedScript = script, ScriptHash = DacComparisonEngine.Hash(script), ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15), IncludedItemIds = request.SelectedItemIds,
            RequiresRiskAcknowledgment = true, Message = "Review the immutable provider plan.", Warnings = [provider.TransactionalDdl ? "DDL runs in a transaction." : "MySQL/MariaDB DDL commits implicitly. A failure can leave some new objects created; inspect audit history and target before retrying."],
            RollbackScript = "-- Recover using a backup or a newly reviewed reverse plan. No automatic data rollback." };
        var plan = new Plan(request, response, commands.ToArray(), tables.Select(t => t.Key).ToArray());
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
                await using var cmd = connection.Command("SELECT pg_advisory_xact_lock(hashtextextended(current_database() || ':SQLDiff.Deployment',0))", transaction); await cmd.ExecuteNonQueryAsync(token);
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
    private static AuditEvent Event(Plan p, string action, string outcome) => new(p.Response.PlanId, action, ProviderRegistry.Identity(p.Request.Target), p.Request.Target.Database, p.Response.ScriptHash, p.ObjectKeys, false, outcome);
}
