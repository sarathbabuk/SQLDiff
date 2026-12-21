using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

var passwords = new List<string>();
try
{
    if (args.Length == 0 || args[0] == "help")
    {
        Console.WriteLine("""
            SQLDiff CLI 2.0 RC
            compare --source-env NAME --target-env NAME [--output report.json]
            compare-snapshots --source-file source.dacpac --target-file target.dacpac [--output report.json]
            snapshot --source-env NAME --output schema.dacpac
            deploy --source-env NAME --target-env NAME --approve-target DATABASE [--acknowledge-risk] [--allow-data-loss] [--output reviewed.sql]
            audit [--output audit.json]
            Environment variables contain SqlClient connection strings; never put passwords on the command line.
            Exit codes: 0 = success/no differences, 2 = differences found, 1 = failed/cancelled.
            """);
        return 0;
    }
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This release supports Windows x64 only.");
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    var flags = new HashSet<string>(StringComparer.Ordinal);
    var allowed = new HashSet<string> { "--source-env", "--target-env", "--source-file", "--target-file", "--output", "--approve-target", "--acknowledge-risk", "--allow-data-loss" };
    for (int index = 1; index < args.Length; index++)
    {
        var key = args[index];
        if (!allowed.Contains(key) || values.ContainsKey(key) || flags.Contains(key)) throw new InvalidOperationException("Unknown or duplicated CLI option.");
        if (key is "--acknowledge-risk" or "--allow-data-loss") flags.Add(key);
        else { if (++index >= args.Length) throw new InvalidOperationException("An option value is missing."); values[key] = args[index]; }
    }
    string Required(string key) => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidOperationException("Missing " + key);
    ConnectionConfig Connection(string key)
    {
        var variable = Required(key);
        var text = Environment.GetEnvironmentVariable(variable) ?? throw new InvalidOperationException("Connection environment variable is missing: " + variable);
        var b = new SqlConnectionStringBuilder(text);
        if (!string.IsNullOrEmpty(b.Password)) passwords.Add(b.Password);
        return new() { Server = b.DataSource, Database = b.InitialCatalog, UseSqlAuthentication = !b.IntegratedSecurity, Username = b.UserID, Password = b.Password,
            Encrypt = b.Encrypt != SqlConnectionEncryptOption.Optional, TrustServerCertificate = b.TrustServerCertificate, MultiSubnetFailover = b.MultiSubnetFailover, ConnectionTimeout = b.ConnectTimeout };
    }
    async Task Output(object data)
    {
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        if (values.TryGetValue("--output", out var path))
        {
            if (File.Exists(path)) throw new InvalidOperationException("Output already exists; choose a new filename.");
            await File.WriteAllTextAsync(path, json);
        }
        else Console.WriteLine(json);
    }
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    DacServices.DisableTelemetry();
    var engine = new DacComparisonEngine();
    var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SQLDiff");
    switch (args[0])
    {
        case "compare":
            using (var comparison = engine.Open(Connection("--source-env"), Connection("--target-env"), false, cancellation.Token))
            { await Output(comparison.Comparison); return comparison.Comparison.DiffItems.Count == 0 ? 0 : 2; }
        case "compare-snapshots":
            using (var comparison = engine.OpenSnapshots(Required("--source-file"), Required("--target-file"), cancellation.Token))
            { await Output(comparison.Comparison); return comparison.Comparison.DiffItems.Count == 0 ? 0 : 2; }
        case "snapshot":
            var source = Connection("--source-env");
            var output = Required("--output");
            if (File.Exists(output)) throw new InvalidOperationException("Output already exists; choose a new filename.");
            var temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                new DacServices(source.ToConnectionString()).Extract(temporary, source.Database, "SQLDiff snapshot", new Version(2, 0), null, null,
                    new DacExtractOptions { ExtractAllTableData = false, VerifyExtraction = true, IgnorePermissions = true, IgnoreUserLoginMappings = true }, cancellation.Token);
                File.Move(temporary, output);
                Console.WriteLine("Schema snapshot saved. It contains database definitions; store it as sensitive project material.");
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return 0;
        case "audit":
            await Output(new AuditStore(directory).Read()); return 0;
        case "deploy":
            var src = Connection("--source-env"); var target = Connection("--target-env");
            if (Required("--approve-target") != target.Database) throw new InvalidOperationException("Approval must exactly match the target database name.");
            using (var before = engine.Open(src, target, flags.Contains("--allow-data-loss"), cancellation.Token))
            using (var service = new DeploymentService(engine, new AuditStore(directory)))
            {
                if (before.Comparison.DiffItems.Count == 0) { Console.WriteLine("No schema differences."); return 0; }
                var plan = service.Generate(new() { Source = src, Target = target, ComparisonFingerprint = before.Comparison.Fingerprint,
                    SelectedItemIds = before.Comparison.DiffItems.Select(i => i.Id).ToList(), AllowDataLoss = flags.Contains("--allow-data-loss") }, cancellation.Token);
                if (values.TryGetValue("--output", out var scriptPath))
                { if (File.Exists(scriptPath)) throw new InvalidOperationException("Output already exists."); await File.WriteAllTextAsync(scriptPath, plan.ConsolidatedScript); }
                var result = service.Execute(new() { PlanId = plan.PlanId, ScriptHash = plan.ScriptHash, Script = plan.ConsolidatedScript,
                    TargetDatabaseConfirmation = target.Database, AcknowledgeRisk = flags.Contains("--acknowledge-risk") }, cancellation.Token);
                Console.WriteLine(JsonSerializer.Serialize(result)); return result.Success ? 0 : 1;
            }
        default: throw new InvalidOperationException("Unknown command. Run SQLDiff.Cli help.");
    }
}
catch (Exception ex)
{
    string message = ex is OperationCanceledException ? "Cancelled. Review deployment history and database state before retrying." : ex.Message;
    foreach (var password in passwords) message = message.Replace(password, "[redacted]", StringComparison.Ordinal);
    Console.Error.WriteLine(message); return 1;
}
