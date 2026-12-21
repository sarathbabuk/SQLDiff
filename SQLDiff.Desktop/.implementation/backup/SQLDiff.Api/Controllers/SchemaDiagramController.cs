using Microsoft.AspNetCore.Mvc;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Controllers;

[ApiController]
[Route("api/schema-diagram")]
public sealed class SchemaDiagramController(SchemaDiagramService diagrams) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Generate(ConnectionConfig connection, CancellationToken token)
    {
        try { return Ok(await diagrams.ReadAsync(connection, token)); }
        catch (OperationCanceledException) { return StatusCode(499, new { message = "Diagram generation cancelled." }); }
        catch (Exception) { return BadRequest(new { message = "Schema metadata could not be read. Verify the provider, database, credentials and metadata permissions." }); }
    }
}
