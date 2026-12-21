using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services;

public sealed class DeploymentService(DacComparisonEngine engine, AuditStore audit) : IDisposable
{
    private sealed record Plan(DeploymentPlanRequest Request, DacComparisonContext Context, DeploymentPlanResponse Response);
    private readonly ConcurrentDictionary<string, Plan> _plans = new();
    private readonly SemaphoreSlim _generation = new(1, 1);
    private Timer? _expiry;
    private readonly ConcurrentDictionary<string, byte> _active = new();
    public bool IsActive(string id) => _active.ContainsKey(id);

    public DeploymentPlanResponse Generate(DeploymentPlanRequest request, CancellationToken cancellation)
    {
        _generation.Wait(cancellation);
        try
        {
            _expiry ??= new Timer(_ => Cleanup(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            Cleanup();
            if (_plans.Count >= 8) throw new InvalidOperationException("Too many pending plans. Execute or discard an existing plan, or wait for expiry.");
            // Capture a private copy. Credentials stay in memory and never enter audit records.
            request = JsonSerializer.Deserialize<DeploymentPlanRequest>(JsonSerializer.Serialize(request))!;
            request.Source = engine.Resolve(request.Source); request.Target = engine.Resolve(request.Target);
            var context = engine.Open(request.Source, request.Target, request.AllowDataLoss, cancellation);
            try
            {
                if (context.Comparison.Fingerprint != request.ComparisonFingerprint) throw new InvalidOperationException("Schema changed since comparison. Compare again.");
                var included = DacComparisonEngine.Select(context, request.SelectedItemIds);
                var generated = context.Result.GenerateScript(request.Target.Database, cancellation);
                if (!generated.Success || !string.IsNullOrWhiteSpace(generated.MasterScript))
                    throw new InvalidOperationException("DacFx could not generate a single-database plan. " + generated.Message);
                var response = new DeploymentPlanResponse
                {
                    PlanId = Guid.NewGuid().ToString("N"), ConsolidatedScript = generated.Script,
                    ScriptHash = DacComparisonEngine.Hash(generated.Script), ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15),
                    IncludedItemIds = included,
                    RequiresRiskAcknowledgment = request.AllowDataLoss || context.Comparison.DiffItems.Any(i => included.Contains(i.Id) && i.RiskLevel == RiskLevel.High),
                    Message = "Review this immutable DacFx plan. Any script edit requires a new plan.",
                    RollbackScript = "-- Recovery requires a database backup or an approved reverse comparison.\n-- This plan does not restore deleted data.\n",
                    Warnings = ["Table recreation is disabled. Unsupported or unverifiable changes fail closed."]
                };
                if (included.Except(request.SelectedItemIds).Any()) response.Warnings.Add("DacFx added required dependencies. Review all included objects before executing.");
                var plan = new Plan(request, context, response);
                audit.Append(Event(plan, "PlanCreated", "Pending"));
                if (!_plans.TryAdd(response.PlanId, plan)) throw new InvalidOperationException("Could not register deployment plan.");
                return response;
            }
            catch { context.Dispose(); throw; }
        }
        finally { _generation.Release(); }
    }

    public void Discard(string id) { if (_plans.TryRemove(id, out var plan)) plan.Context.Dispose(); }
    private Plan Find(string id) => _plans.TryGetValue(id, out var plan) && plan.Response.ExpiresAt > DateTimeOffset.UtcNow ? plan : throw new InvalidOperationException("Deployment plan expired or was already used. Generate a new plan.");

    public PreflightResult Preflight(string id, CancellationToken cancellation)
    {
        var plan = Find(id);
        using var current = engine.Open(plan.Request.Source, plan.Request.Target, plan.Request.AllowDataLoss, cancellation);
        if (current.Comparison.Fingerprint != plan.Request.ComparisonFingerprint)
            return new() { Issues = [new() { Severity = "Blocker", ObjectName = "Schema", Message = "Schema changed since plan creation. Compare again." }] };
        return PreflightService.RunForPlan(plan.Request.Source, plan.Request.Target,
            plan.Context.Comparison.DiffItems.Where(i => plan.Response.IncludedItemIds.Contains(i.Id)).ToList(), cancellation);
    }

    public ExecuteSyncResult Execute(ApprovedExecutionRequest request, CancellationToken cancellation)
    {
        var plan = Find(request.PlanId);
        try { audit.EnsureReadyForTarget(plan.Request.Target.Server, plan.Request.Target.Database); }
        catch (Exception ex) { throw new InvalidOperationException("Audit validation or prior deployment review is required before execution. " + (ex is InvalidOperationException ? ex.Message : "Audit records could not be verified.")); }
        if (request.IsRollback) throw new InvalidOperationException("Rollback flags cannot bypass deployment approval. Create a new reverse comparison.");
        if (request.ScriptHash != plan.Response.ScriptHash || DacComparisonEngine.Hash(request.Script) != plan.Response.ScriptHash)
            throw new InvalidOperationException("The script differs from the approved plan. Regenerate the plan; edited scripts cannot be executed.");
        if (!string.Equals(request.TargetDatabaseConfirmation, plan.Request.Target.Database, StringComparison.Ordinal))
            throw new InvalidOperationException("Type the exact target database name to approve execution.");
        if (plan.Response.RequiresRiskAcknowledgment && !request.AcknowledgeRisk)
            throw new InvalidOperationException("Explicit risk acknowledgment is required.");
        if (!_plans.TryRemove(request.PlanId, out var claimed) || claimed != plan) throw new InvalidOperationException("Plan was already claimed by another execution.");
        _active.TryAdd(request.PlanId, 0);
        using var context = plan.Context;
        var watch = Stopwatch.StartNew();
        bool published = false;
        try
        {
            using var lease = new SqlConnection(plan.Request.Target.ToConnectionString()); lease.Open();
            using var command = new SqlCommand("DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource=N'SQLDiff.Deployment', @LockMode=N'Exclusive', @LockOwner=N'Session', @LockTimeout=0; SELECT @r;", lease);
            if (Convert.ToInt32(command.ExecuteScalar()) < 0) throw new InvalidOperationException("Another SQLDiff deployment is already running against this database.");
            using var fresh = engine.Open(plan.Request.Source, plan.Request.Target, plan.Request.AllowDataLoss, cancellation);
            if (fresh.Comparison.Fingerprint != plan.Request.ComparisonFingerprint) throw new InvalidOperationException("Schema changed since plan creation. Compare again.");
            var preflight = PreflightService.RunForPlan(plan.Request.Source, plan.Request.Target, context.Comparison.DiffItems.Where(i => plan.Response.IncludedItemIds.Contains(i.Id)).ToList(), cancellation);
            if (!preflight.CanExecute) throw new InvalidOperationException("Preflight blocked execution: " + string.Join("; ", preflight.Issues.Where(i => i.Severity == "Blocker").Select(i => i.Message)));
            audit.Append(Event(plan, "ExecutionStarted", "Running")); // Fail closed before any DDL if audit is unavailable.
            cancellation.ThrowIfCancellationRequested();
            var result = context.Result.PublishChangesToDatabase(cancellation);
            if (!result.Success) throw new InvalidOperationException("DacFx deployment failed. " + string.Join("; ", result.Errors.Select(e => e.ToString())));
            published = true;
            // Verify requested objects converge and all unselected differences remain unchanged.
            using var after = engine.Open(plan.Request.Source, plan.Request.Target, plan.Request.AllowDataLoss, cancellation);
            bool selectedRemain = after.Comparison.DiffItems.Any(i => plan.Response.IncludedItemIds.Contains(i.Id));
            var beforeOther = context.Comparison.DiffItems.Where(i => !plan.Response.IncludedItemIds.Contains(i.Id)).ToDictionary(i => i.Id, i => (i.SourceDdl, i.TargetDdl, i.Status));
            var afterOther = after.Comparison.DiffItems.Where(i => !plan.Response.IncludedItemIds.Contains(i.Id)).ToDictionary(i => i.Id, i => (i.SourceDdl, i.TargetDdl, i.Status));
            bool untouched = beforeOther.Count == afterOther.Count && beforeOther.All(p => afterOther.TryGetValue(p.Key, out var value) && p.Value == value);
            if (selectedRemain || !untouched) throw new InvalidOperationException("Deployment was applied but verification found remaining or unexpected schema differences. Review the database and audit history before any further changes.");
            audit.Append(Event(plan, "ExecutionVerified", "Succeeded"));
            return new() { Success = true, Message = "DacFx deployment applied and schema verification passed.", ElapsedMilliseconds = watch.Elapsed.TotalMilliseconds,
                Logs = ["[COMPLETE] Selected changes verified; unselected differences preserved.", "Audit plan: " + plan.Response.PlanId] };
        }
        catch (Exception ex)
        {
            string outcome = published ? "AppliedVerificationIncomplete" : ex is OperationCanceledException ? "CancelledReviewRequired" : "FailedReviewRequired";
            string message = Redact(ex.Message, plan.Request);
            try { audit.Append(Event(plan, "ExecutionFinished", outcome)); }
            catch { message += " Audit recording also failed; preserve application data and review the database before retrying."; }
            return new() { Success = false, Message = message, ElapsedMilliseconds = watch.Elapsed.TotalMilliseconds,
                Logs = ["[REVIEW REQUIRED] " + outcome, "No automatic retry was attempted. Check database state and audit plan " + plan.Response.PlanId] };
        }
        finally { _active.TryRemove(request.PlanId, out _); }
    }
    private static string Redact(string message, DeploymentPlanRequest request)
    {
        foreach (var password in new[] { request.Source.Password, request.Target.Password }.Where(p => !string.IsNullOrEmpty(p))) message = message.Replace(password, "[redacted]", StringComparison.Ordinal);
        return message;
    }
    private static AuditEvent Event(Plan p, string action, string outcome) => new(p.Response.PlanId, action, p.Request.Target.Server, p.Request.Target.Database, p.Response.ScriptHash,
        p.Context.Comparison.DiffItems.Where(i => p.Response.IncludedItemIds.Contains(i.Id)).Select(i => i.Type + ":" + i.Name).ToArray(), p.Request.AllowDataLoss, outcome);
    private void Cleanup()
    {
        foreach (var pair in _plans.Where(p => p.Value.Response.ExpiresAt <= DateTimeOffset.UtcNow)) Discard(pair.Key);
    }
    public void Dispose() { _expiry?.Dispose(); foreach (var id in _plans.Keys) Discard(id); _generation.Dispose(); }
}
