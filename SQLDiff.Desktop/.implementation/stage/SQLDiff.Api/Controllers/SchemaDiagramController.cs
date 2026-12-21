using Microsoft.AspNetCore.Mvc;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Controllers;

[ApiController]
[Route("api/schema-diagram")]
public sealed class SchemaDiagramController(SchemaDiagramService diagrams, ILogger<SchemaDiagramController> logger) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Generate(ConnectionConfig connection, CancellationToken token)
    {
        try { return Ok(await diagrams.ReadAsync(connection, token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return StatusCode(499, new { message = "Diagram generation cancelled." }); }
        catch (Exception ex)
        {
            var failure = SchemaDiagramErrors.Describe(ex); string reference = HttpContext.TraceIdentifier;
            // Log categories only. Driver messages can contain credentials, SQL text or private schema values.
            logger.LogWarning("Schema diagram failure {Reference}: {Code}, stage {Stage}, database code {DatabaseErrorCode}", reference, failure.Code, failure.Stage, failure.DatabaseErrorCode);
            return BadRequest(new { failure.Message, failure.Code, failure.Stage, failure.DatabaseErrorCode, reference });
        }
    }
}
