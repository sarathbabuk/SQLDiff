using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.FileProviders;
using SQLDiff.Api.Services;

namespace SQLDiff.Api;

public static class Program
{
    public static WebApplication CreateWebApplication(string[] args, DesktopSession? session = null, string? dataDirectory = null, byte[]? noticesArchive = null)
    {
        var appDirectory = AppContext.BaseDirectory;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = appDirectory });
        var stateDirectory = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SQLDiff");
        Directory.CreateDirectory(stateDirectory);
        session ??= new DesktopSession();
        builder.Services.AddSingleton(session);
        builder.Services.AddSingleton(new Controllers.NoticeArchive(noticesArchive));
        builder.Services.AddSingleton(new ProfileService(Path.Combine(stateDirectory, "profiles.json")));
        builder.Services.AddSingleton(new ProjectService(Path.Combine(stateDirectory, "projects.json")));
        builder.Services.AddSingleton(new AuditStore(stateDirectory));
        builder.Services.AddSingleton<DacComparisonEngine>();
        builder.Services.AddSingleton<DeploymentService>();
        builder.Services.AddSingleton<Providers.ProviderRegistry>();
        builder.Services.AddSingleton<SchemaDiagramService>();
        builder.Services.AddSingleton<Providers.ProviderDeploymentService>();
        builder.Services.AddSingleton(new Migrations.MigrationJournal(stateDirectory));
        builder.Services.AddSingleton<Migrations.MigrationService>();
        builder.Services.AddControllers().AddApplicationPart(typeof(Program).Assembly);
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                RateLimitPartition.GetConcurrencyLimiter("desktop", _ => new ConcurrencyLimiterOptions { PermitLimit = 4, QueueLimit = 0 }));
        });
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 2 * 1024 * 1024);
        // Embedded production assets are authoritative. A development folder cannot replace them at runtime.
        builder.Environment.WebRootFileProvider = new ManifestEmbeddedFileProvider(typeof(Program).Assembly, "wwwroot");
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var address = context.Connection.RemoteIpAddress;
            if (address == null || !IPAddress.IsLoopback(address) || context.Request.Host.Host != "127.0.0.1")
            { context.Response.StatusCode = 403; return; }
            string origin = context.Request.Headers.Origin.ToString();
            string expected = "http://" + context.Request.Host;
            if ((origin.Length > 0 && !string.Equals(origin, expected, StringComparison.Ordinal)) || context.Request.Headers["Sec-Fetch-Site"] == "cross-site")
            { context.Response.StatusCode = 403; return; }
            context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:; worker-src 'self' blob:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (!session.Validate(context.Request.Headers[DesktopSession.Header].ToString()))
                { context.Response.StatusCode = 401; return; }
            }
            try { await next(); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (Exception)
            {
                // Detailed SQL/connection errors can contain credentials or schema text. Keep the response bounded.
                if (!context.Response.HasStarted)
                {
                    context.Response.Clear(); context.Response.StatusCode = 500;
                    context.Response.Headers.CacheControl = "no-store";
                    await context.Response.WriteAsJsonAsync(new { message = "The operation failed. Review application data integrity and retry after resolving the cause.", reference = context.TraceIdentifier });
                }
            }
        });
        app.UseWhen(c => c.Request.Path.StartsWithSegments("/api"), branch => branch.UseRateLimiter());
        app.UseDefaultFiles(); app.UseStaticFiles();
        app.MapControllers();
        app.MapFallbackToFile("index.html");
        // Bind only loopback with an OS-assigned port; never allow a URL argument to widen exposure.
        app.Urls.Clear(); app.Urls.Add("http://127.0.0.1:0");
        return app;
    }
}
