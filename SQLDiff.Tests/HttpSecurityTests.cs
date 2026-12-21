using System.Net;
using System.Net.Http.Json;
using SQLDiff.Api;
using SQLDiff.Api.Services;

namespace SQLDiff.Tests;

public sealed class HttpSecurityTests
{
    [Fact]
    public async Task LocalApiRejectsMissingSecretsCrossOriginAndLegacyBypassesAndNeverListsPasswords()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SQLDiff_HttpTest_" + Guid.NewGuid().ToString("N"));
        var session = new DesktopSession();
        await using var app = Program.CreateWebApplication([], session, directory);
        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/projects")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/schema-diagram", new { server = "example", database = "test" })).StatusCode);
            client.DefaultRequestHeaders.Add(DesktopSession.Header, session.Token);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/projects")).StatusCode);
            var diagram = await client.PostAsJsonAsync("/api/schema-diagram", new { provider = "Unknown", server = "example", database = "test", password = "diagram-secret" });
            Assert.Equal(HttpStatusCode.BadRequest, diagram.StatusCode); Assert.DoesNotContain("diagram-secret", await diagram.Content.ReadAsStringAsync());
            var diagramError = await diagram.Content.ReadAsStringAsync(); Assert.Contains("ConnectionSettings", diagramError); Assert.Contains("reference", diagramError);
            client.DefaultRequestHeaders.Add("Origin", "https://untrusted.invalid");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/projects")).StatusCode);
            client.DefaultRequestHeaders.Remove("Origin");
            var bypass = await client.PostAsJsonAsync("/api/diff/execute-sync", new { isRollback = true, script = "SELECT 1" });
            Assert.Equal(HttpStatusCode.Conflict, bypass.StatusCode);
            var save = await client.PostAsJsonAsync("/api/profiles", new { id = "secret-profile", name = "Test", rememberPassword = true, config = new { server = "example", database = "test", useSqlAuthentication = true, username = "test", password = "never-return-this" } });
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);
            Assert.DoesNotContain("never-return-this", await save.Content.ReadAsStringAsync());
            var profiles = await client.GetStringAsync("/api/profiles");
            Assert.DoesNotContain("never-return-this", profiles);
            Assert.Contains("credentialProfileId", profiles);
            var index = await client.GetAsync("/"); Assert.Equal(HttpStatusCode.OK, index.StatusCode);
            Assert.Contains("connect-src 'self'", index.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("no-store", (await client.GetAsync("/api/projects")).Headers.CacheControl?.ToString());
        }
        finally { await app.StopAsync(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
