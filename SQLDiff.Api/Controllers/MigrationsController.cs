using Microsoft.AspNetCore.Mvc;
using SQLDiff.Api.Migrations;
using SQLDiff.Api.Models;
using SQLDiff.Api.Providers;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Controllers;

[ApiController]
[Route("api/migrations")]
public sealed class MigrationsController(MigrationService service, MigrationJournal journal, ProviderRegistry providers, AuditStore audit) : ControllerBase
{
    [HttpGet("capabilities")]
    public IActionResult Capabilities() => Ok(new { providers = ProviderIds.All, directions = new[] { "SqlServer->MySql", "MySql->SqlServer" }, offline = "Implemented; live cross-engine qualification pending", lowDowntime = "Blocked: snapshot/replay qualification and binlog TLS support pending", qualifiedVersions = Array.Empty<string>(), maxValueBytes = 16 * 1024 * 1024 });
    [HttpPost("catalog")]
    public async Task<IActionResult> Catalog(ConnectionConfig config, CancellationToken token) => await Guard(async () => Ok(await providers.DiscoverAsync(config, token)));
    [HttpPost("assessment")]
    public async Task<IActionResult> Assess(MigrationRequest request, CancellationToken token) => await Guard(async () => Ok(await service.AssessAsync(request, token)));
    [HttpPost("plans")]
    public async Task<IActionResult> Plan(MigrationRequest request, CancellationToken token) => await Guard(async () => Ok(await service.CreatePlanAsync(request, token)));
    [HttpPost("plans/{id}/approve")]
    public async Task<IActionResult> Approve(string id, MigrationApproval approval, CancellationToken token) => await Guard(async () => Ok(await service.ApproveAsync(id, approval, token)));
    [HttpGet("jobs")]
    public IActionResult Jobs() => Ok(journal.Jobs());
    [HttpGet("jobs/{id}")]
    public IActionResult Job(string id) => Ok(journal.Job(id));
    [HttpGet("jobs/{id}/plan")]
    public IActionResult JobPlan(string id) { var plan = journal.PlanForJob(id); return Ok(new MigrationPlanSummary(plan.Id, plan.Hash, plan.Expires, plan.Assessment)); }
    [HttpPost("jobs/{id}/start")]
    public IActionResult Start(string id)
    {
        try
        {
            using (journal.Lease(id))
            {
                journal.Update(id, j => j.State == "Approved" ? j with { State = "Starting" } : throw new InvalidOperationException("Explicitly resume this job before starting."));
            }
            try { WorkerLauncher.Start(id); } catch { journal.Update(id, j => j with { State = "Interrupted", Message = "Worker startup failed; explicitly resume." }); throw; }
            return Accepted(new { id });
        }
        catch (Exception) { return Conflict(new { message = "Worker could not start. Check job state and whether another worker owns this job." }); }
    }
    [HttpPost("jobs/{id}/pause")]
    public IActionResult Pause(string id) => Ok(service.Action(id, "Pause"));
    [HttpPost("jobs/{id}/abort")]
    public IActionResult Abort(string id)
    {
        var result = service.Action(id, "Abort");
        try { using var lease = journal.Lease(id); result = journal.Update(id, j => j with { State = "Aborted" }); audit.Append(MigrationService.Event(journal.PlanForJob(id), "MigrationAborted", "CancelledReviewRequired")); } catch (IOException) { }
        return Ok(result);
    }
    [HttpPost("jobs/{id}/resume")]
    public IActionResult Resume(string id, MigrationApproval approval)
    {
        try
        {
            using var lease = journal.Lease(id);
            journal.Update(id, j => MigrationStates.Active.Contains(j.State) ? j with { State = "Interrupted" } : j);
            return Ok(service.Action(id, "Resume", approval));
        }
        catch (IOException) { return Conflict(new { message = "An active worker owns this job. Pause it first." }); }
    }
    [HttpPost("jobs/{id}/cutover")]
    public async Task<IActionResult> Cutover(string id, MigrationApproval approval, CancellationToken token) => await Guard(async () => Ok(await new MigrationWorker(providers, journal, audit).CutoverAsync(id, approval, token)));
    private async Task<IActionResult> Guard(Func<Task<IActionResult>> operation)
    {
        try { return await operation(); }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Migration operation cancelled. Inspect job state before continuing." }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (Exception) { return BadRequest(new { message = "Migration operation failed. Verify provider, permissions, job integrity and database state. No automatic retry was performed." }); }
    }
}
