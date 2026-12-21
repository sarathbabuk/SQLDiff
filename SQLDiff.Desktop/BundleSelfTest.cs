using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Model;
using Microsoft.Web.WebView2.Core;
using SQLDiff.Api.Services;

namespace SQLDiff.Desktop;

/// <summary>Checks the published bundle without opening a window or connecting to a user database.</summary>
internal static class BundleSelfTest
{
    public static async Task<int> RunAsync(string? reportPath)
    {
        var checks = new Dictionary<string, string>();
        string temporary = Path.Combine(Path.GetTempPath(), "SQLDiffBundleCheck_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        int exitCode = 0;
        try
        {
            checks["DotNetRuntime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
            checks["WebView2"] = CoreWebView2Environment.GetAvailableBrowserVersionString();
            var session = new DesktopSession();
            await using (var app = SQLDiff.Api.Program.CreateWebApplication([], session, Path.Combine(temporary, "state"), ThirdPartyNotices.Read()))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                await app.StartAsync(timeout.Token);
                using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(20) };
                if ((await client.GetAsync("/api/projects", timeout.Token)).StatusCode != HttpStatusCode.Unauthorized)
                    throw new InvalidOperationException("Bundled API did not reject an unauthenticated request.");
                if ((await client.PostAsync("/api/schema-diagram", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), timeout.Token)).StatusCode != HttpStatusCode.Unauthorized)
                    throw new InvalidOperationException("Bundled diagram endpoint did not require the desktop session.");
                client.DefaultRequestHeaders.Add(DesktopSession.Header, session.Token);
                (await client.GetAsync("/api/projects", timeout.Token)).EnsureSuccessStatusCode();
                checks["ProtectedApi"] = "Passed";
                (await client.GetAsync("/api/migrations/jobs", timeout.Token)).EnsureSuccessStatusCode();
                string capabilities = await client.GetStringAsync("/api/migrations/capabilities", timeout.Token);
                if (!capabilities.Contains("Blocked", StringComparison.Ordinal)) throw new InvalidOperationException("Unqualified CDC must remain blocked.");
                checks["ProtectedMigrationJournal"] = "Passed";
                var notices = await client.GetByteArrayAsync("/api/notices", timeout.Token);
                using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(notices)))
                    if (zip.GetEntry("component-inventory.json") == null || zip.GetEntry("THIRD-PARTY-NOTICES.md") == null) throw new InvalidOperationException("Embedded notices are incomplete.");
                checks["EmbeddedLicenseArchive"] = "Passed";
                string html = await client.GetStringAsync("/", timeout.Token);
                var script = Regex.Match(html, "src=\"(?<path>/assets/[^\"]+\\.js)\"");
                if (!script.Success) throw new InvalidOperationException("Bundled frontend entry point is missing.");
                string javascript = await client.GetStringAsync(script.Groups["path"].Value, timeout.Token);
                if (!javascript.Contains("Deployment history", StringComparison.Ordinal))
                    throw new InvalidOperationException("Bundled frontend is not the expected release.");
                if (!javascript.Contains("Schema diagram", StringComparison.Ordinal))
                    throw new InvalidOperationException("Bundled schema diagram UI is missing.");
                checks["ProtectedSchemaDiagramAndFrontend"] = "Passed";
                checks["EmbeddedFrontend"] = "Passed";
                await app.StopAsync(timeout.Token);
            }

            // Loading, scripting, packaging, and comparing offline models exercises dynamically loaded DacFx providers.
            DacServices.DisableTelemetry();
            string sourceFile = Path.Combine(temporary, "source.dacpac");
            string targetFile = Path.Combine(temporary, "target.dacpac");
            using (var source = new TSqlModel(SqlServerVersion.Sql160, new TSqlModelOptions()))
            using (var target = new TSqlModel(SqlServerVersion.Sql160, new TSqlModelOptions()))
            {
                source.AddObjects("CREATE TABLE [dbo].[BundleProbe] ([Id] INT NOT NULL);");
                DacPackageExtensions.BuildPackage(sourceFile, source, new PackageMetadata { Name = "BundleSource", Version = "1.0.0.0" });
                DacPackageExtensions.BuildPackage(targetFile, target, new PackageMetadata { Name = "BundleTarget", Version = "1.0.0.0" });
            }
            using var comparison = new DacComparisonEngine().OpenSnapshots(sourceFile, targetFile, CancellationToken.None);
            if (!comparison.Comparison.DiffItems.Any(i => i.Name.Contains("BundleProbe", StringComparison.Ordinal)))
                throw new InvalidOperationException("Bundled DacFx did not detect the expected schema difference.");
            checks["DacFxOfflineComparison"] = "Passed";
            checks["SqlBatchParser"] = SqlBatchParser.Parse("SELECT 'first\nGO\nlast';\nGO\nSELECT 2;").Count == 2
                ? "Passed" : throw new InvalidOperationException("Bundled SQL parser failed.");
            foreach (string provider in SQLDiff.Api.Providers.ProviderIds.All)
            {
                using var connection = new SQLDiff.Api.Providers.RelationalProvider(provider).CreateConnection(new() { Provider = provider, Server = "localhost", Database = "bundle_check", UseSqlAuthentication = true, Authentication = "Password", Username = "bundle_check" });
                checks["Driver_" + provider] = connection.GetType().FullName ?? throw new InvalidOperationException("Provider type metadata missing.");
            }
            checks["BinlogPackage"] = typeof(MySqlCdc.BinlogClient).Assembly.GetName().Version?.ToString() ?? throw new InvalidOperationException("Binlog version metadata missing.");
            var journal = new SQLDiff.Api.Migrations.MigrationJournal(temporary);
            var migrationPlan = new SQLDiff.Api.Migrations.MigrationPlan();
            migrationPlan.Hash = SQLDiff.Api.Migrations.MigrationService.PlanHash(migrationPlan);
            journal.SavePlan(migrationPlan); var job = journal.Approve(migrationPlan);
            if (new SQLDiff.Api.Migrations.MigrationJournal(temporary).PlanForJob(job.Id).Hash != migrationPlan.Hash) throw new InvalidOperationException("Journal persistence failed.");
            using (journal.Lease(job.Id))
            {
                try { using var duplicate = journal.Lease(job.Id); throw new InvalidOperationException("Duplicate worker ownership was allowed."); }
                catch (IOException) { }
            }
            checks["WorkerOwnershipAndPersistence"] = "Passed";
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable.");
            string childReport = Path.Combine(temporary, "worker-cli-check.txt");
            var info = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
            foreach (string argument in new[] { "--cli", "migration", "help", "--output", childReport }) info.ArgumentList.Add(argument);
            using var child = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("Bundled background command could not start.");
            using var childTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await child.WaitForExitAsync(childTimeout.Token); }
            catch (OperationCanceledException) { child.Kill(entireProcessTree: true); throw new InvalidOperationException("Bundled headless command timed out."); }
            if (child.ExitCode != 0 || !File.Exists(childReport) || !(await File.ReadAllTextAsync(childReport)).Contains("migration assess", StringComparison.Ordinal)) throw new InvalidOperationException("Bundled headless CLI failed.");
            checks["HeadlessProcessStartup"] = "Passed";
        }
        catch (Exception ex)
        {
            exitCode = 1;
            checks["Error"] = ex.ToString();
        }
        finally
        {
            string resolved = Path.GetFullPath(temporary);
            string permitted = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar + "SQLDiffBundleCheck_";
            if (resolved.StartsWith(permitted, StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.Delete(resolved, true); }
                catch (Exception ex) { checks["TemporaryCleanup"] = ex.GetType().Name; }
            }
        }
        try
        {
            reportPath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SQLDiff", "diagnostics", "bundle-" + Guid.NewGuid().ToString("N") + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            await using var report = new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            await JsonSerializer.SerializeAsync(report, new { passed = exitCode == 0, timestampUtc = DateTimeOffset.UtcNow, checks }, new JsonSerializerOptions { WriteIndented = true });
        }
        catch { exitCode = 1; }
        return exitCode;
    }
}
