using Microsoft.AspNetCore.Mvc;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Controllers;

[ApiController]
[Route("api/audit")]
public sealed class AuditController(AuditStore store, DeploymentService deployments) : ControllerBase
{

    public sealed class ReviewRequest
    {
        public string PlanId { get; set; } = "";
        public string TargetDatabaseConfirmation { get; set; } = "";
        public string Note { get; set; } = "";
    }
    [HttpPost("review")]
    public IActionResult Review(ReviewRequest request)
    {
        if (deployments.IsActive(request.PlanId)) return Conflict(new { message = "The deployment is still running. Wait for completion before recording a review." });
        try { store.AcknowledgeReview(request.PlanId, request.TargetDatabaseConfirmation, request.Note); return Ok(new { message = "Review acknowledgment recorded. This does not itself restore or verify the database." }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpGet]
    public IActionResult Get()
    {
        try { var records = store.Read(); return Ok(new { integrityVerified = true, total = records.Count, records = records.Reverse().Take(500) }); }
        catch (Exception) { return Conflict(new { integrityVerified = false, message = "Audit integrity verification failed. Preserve the audit directory and recover from a trusted backup before deploying." }); }
    }
}
