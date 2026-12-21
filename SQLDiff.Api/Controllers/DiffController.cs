using Microsoft.AspNetCore.Mvc;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Controllers;

[ApiController]
[Route("api/diff")]
public sealed class DiffController(DeploymentService deployments, SQLDiff.Api.Providers.ProviderRegistry providers, SQLDiff.Api.Providers.ProviderDeploymentService native) : ControllerBase
{
    [HttpPost("connect-test")]
    public async Task<IActionResult> TestConnection(ConnectionConfig config, CancellationToken cancellation)
    {
        try { await using var connection = providers.Get(config.Provider).CreateConnection(providers.Resolve(config)); await connection.OpenAsync(cancellation); return Ok(new { success = true, message = "Connected." }); }
        catch (Exception) { return Ok(new { success = false, message = "Connection failed. Check the selected provider, credentials, endpoint and TLS settings." }); }
    }
    [HttpPost("databases")]
    public async Task<IActionResult> Databases(ConnectionConfig config, CancellationToken cancellation)
    {
        try { return Ok(await providers.Get(config.Provider).DatabasesAsync(providers.Resolve(config), cancellation)); }
        catch (Exception) { return BadRequest(new { message = "Database discovery failed. Verify provider, credentials and permissions." }); }
    }

    [HttpPost("compare")]
    public async Task<IActionResult> Compare(CompareRequest request, CancellationToken cancellation)
    {
        try
        {
            var result = await providers.CompareAsync(request, cancellation);
            return Ok(result);
        }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Comparison cancelled." }); }
        catch (Exception ex) { return BadRequest(new { message = Clean(ex.Message, request.Source, request.Target) }); }
    }

    [HttpPost("sync-script")]
    public async Task<IActionResult> Generate(DeploymentPlanRequest request, CancellationToken cancellation)
    {
        try
        {
            if (request.Source.Provider == "SqlServer" && request.Target.Provider == "SqlServer")
            {
                try { return Ok(await Task.Run(() => deployments.Generate(request, cancellation), cancellation)); }
                catch (InvalidOperationException ex) when (SQLDiff.Api.Providers.ProviderRegistry.IsViewDefinitionError(ex))
                { return Ok(await native.GenerateAsync(request, cancellation)); }
            }
            return Ok(await native.GenerateAsync(request, cancellation));
        }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Planning cancelled." }); }
        catch (Exception ex) { return BadRequest(new { message = Clean(ex.Message, request.Source, request.Target) }); }
    }

    public sealed class PlanReference { public string PlanId { get; set; } = ""; }
    [HttpPost("preflight")]
    public async Task<IActionResult> Preflight(PlanReference request, CancellationToken cancellation)
    {
        try { return Ok(request.PlanId.StartsWith("native_", StringComparison.Ordinal) ? await native.PreflightAsync(request.PlanId, cancellation) : await Task.Run(() => deployments.Preflight(request.PlanId, cancellation), cancellation)); }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Preflight cancelled." }); }
        catch (Exception) { return BadRequest(new { message = "Preflight could not complete. Verify the connection and generate a current plan." }); }
    }

    [HttpPost("execute-sync")]
    public async Task<IActionResult> Execute(ApprovedExecutionRequest request, CancellationToken cancellation)
    {
        try { return Ok(request.PlanId.StartsWith("native_", StringComparison.Ordinal) ? await native.ExecuteAsync(request, cancellation) : await Task.Run(() => deployments.Execute(request, cancellation), cancellation)); }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Cancelled. Review deployment history and database state before retrying." }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpDelete("plans/{id}")]
    public IActionResult Discard(string id) { if (id.StartsWith("native_", StringComparison.Ordinal)) native.Discard(id); else deployments.Discard(id); return NoContent(); }

    [HttpPost("rollback-script")]
    public IActionResult LegacyRollback() => StatusCode(410, new { message = "Automatic rollback scripts have been retired. Restore a backup or create a new reverse comparison and approved deployment plan." });

    private static string Clean(string message, params ConnectionConfig[] configs)
    {
        foreach (var password in configs.Where(c => c != null).Select(c => c.Password).Where(p => !string.IsNullOrEmpty(p))) message = message.Replace(password, "[redacted]", StringComparison.Ordinal);
        return message.Length > 2500 ? message[..2500] : message;
    }
}
