using Microsoft.AspNetCore.Mvc;

namespace SQLDiff.Api.Controllers;

public sealed record NoticeArchive(byte[]? Content);
[ApiController]
[Route("api/notices")]
public sealed class NoticesController(NoticeArchive archive) : ControllerBase
{
    [HttpGet]
    public IActionResult Download() => archive.Content == null ? NotFound(new { message = "Notices are available in the packaged desktop build." }) : File(archive.Content, "application/zip", "SQLDiff-ThirdParty-Notices.zip");
}
