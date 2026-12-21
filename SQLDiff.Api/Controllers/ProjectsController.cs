using Microsoft.AspNetCore.Mvc;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Controllers;

[ApiController]
[Route("api/projects")]
public class ProjectsController(ProjectService projects) : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok(projects.GetAll());

    [HttpPost]
    public IActionResult Save([FromBody] ComparisonProject project)
    {
        if (string.IsNullOrWhiteSpace(project.Name)) return BadRequest(new { message = "Project name is required." });
        return Ok(projects.Save(project));
    }

    [HttpDelete("{id}")]
    public IActionResult Delete(string id) => Ok(projects.Delete(id));

    [HttpPut("workspace")]
    public IActionResult Workspace([FromBody] WorkspaceRequest workspace)
    {
        if (workspace.Tabs == null || workspace.Tabs.Count == 0) return BadRequest(new { message = "Workspace must contain at least one tab." });
        projects.SaveWorkspace(workspace);
        return NoContent();
    }
}
