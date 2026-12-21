using Microsoft.AspNetCore.Mvc;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Controllers;

[ApiController]
[Route("api/diff")]
public sealed class DiffController(DacComparisonEngine engine, DeploymentService deployments) : ControllerBase
{
    [HttpPost("connect-test")]
    public IActionResult TestConnection(ConnectionConfig config)
    {
        bool success = SchemaReader.TestConnection(engine.Resolve(config), out string message);
        return Ok(new { success, message = Clean(message, config) });
    }

    [HttpPost("databases")]
    public IActionResult Databases(ConnectionConfig config)
    {
        try { return Ok(SchemaReader.GetDatabases(engine.Resolve(config))); }
        catch (Exception ex) { return BadRequest(new { message = Clean(ex.Message, config) }); }
    }

    [HttpPost("compare")]
    public async Task<IActionResult> Compare(CompareRequest request, CancellationToken cancellation)
    {
        try
        {
            var result = await Task.Run(() => { using var context = engine.Open(request.Source, request.Target, false, cancellation); return context.Comparison; }, cancellation);
            return Ok(result);
        }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Comparison cancelled." }); }
        catch (Exception ex) { return BadRequest(new { message = Clean(ex.Message, request.Source, request.Target) }); }
    }

    [HttpPost("sync-script")]
    public async Task<IActionResult> Generate(DeploymentPlanRequest request, CancellationToken cancellation)
    {
        try { return Ok(await Task.Run(() => deployments.Generate(request, cancellation), cancellation)); }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Planning cancelled." }); }
        catch (Exception ex) { return BadRequest(new { message = Clean(ex.Message, request.Source, request.Target) }); }
    }

    public sealed class PlanReference { public string PlanId { get; set; } = ""; }
    [HttpPost("preflight")]
    public async Task<IActionResult> Preflight(PlanReference request, CancellationToken cancellation)
    {
        try { return Ok(await Task.Run(() => deployments.Preflight(request.PlanId, cancellation), cancellation)); }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Preflight cancelled." }); }
        catch (Exception) { return BadRequest(new { message = "Preflight could not complete. Verify the connection and generate a current plan." }); }
    }

    [HttpPost("execute-sync")]
    public async Task<IActionResult> Execute(ApprovedExecutionRequest request, CancellationToken cancellation)
    {
        try { return Ok(await Task.Run(() => deployments.Execute(request, cancellation), cancellation)); }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Cancelled. Review deployment history and database state before retrying." }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpDelete("plans/{id}")]
    public IActionResult Discard(string id) { deployments.Discard(id); return NoContent(); }

    [HttpPost("rollback-script")]
    public IActionResult LegacyRollback() => StatusCode(410, new { message = "Automatic rollback scripts have been retired. Restore a backup or create a new reverse comparison and approved deployment plan." });

    private static string Clean(string message, params ConnectionConfig[] configs)
    {
        foreach (var password in configs.Where(c => c != null).Select(c => c.Password).Where(p => !string.IsNullOrEmpty(p))) message = message.Replace(password, "[redacted]", StringComparison.Ordinal);
        return message.Length > 2500 ? message[..2500] : message;
    }
}
