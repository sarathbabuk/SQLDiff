using System.Text.Json;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using SQLDiff.Api.Providers;
using SQLDiff.Api.Migrations;
using Microsoft.SqlServer.Dac;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

var passwords = new List<string>();
try
{
    if (args.Length == 0 || args[0] == "help")
    {
        Console.WriteLine("""
            SQLDiff CLI 2.1 internal preview
            compare --source-env NAME --target-env NAME [--output report.json]
            compare-snapshots --source-file source.dacpac --target-file target.dacpac [--output report.json]
            snapshot --source-env NAME --output schema.dacpac
            deploy --source-env NAME --target-env NAME --approve-target DATABASE [--acknowledge-risk] [--allow-data-loss] [--output reviewed.sql]
            audit [--output audit.json]
            Use --source-provider/--target-provider SqlServer|PostgreSql|MySql|MariaDb.
            migration help — schema/data migration commands.
            Environment variables contain provider-native connection strings; never put passwords on the command line.
            Exit codes: 0 = success/no differences, 2 = differences found, 1 = failed/cancelled.
            """);
        return 0;
    }
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This release supports Windows x64 only.");
    if (args[0] == "migration") return await MigrationConsole.RunAsync(args.Skip(1).ToArray(), Console.Out, Console.Error, CancellationToken.None);
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    var flags = new HashSet<string>(StringComparer.Ordinal);
    var allowed = new HashSet<string> { "--source-provider", "--target-provider", "--source-env", "--target-env", "--source-file", "--target-file", "--output", "--approve-target", "--acknowledge-risk", "--allow-data-loss" };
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
        string provider = values.GetValueOrDefault(key == "--source-env" ? "--source-provider" : "--target-provider") ?? "SqlServer";
        ProviderIds.Validate(provider);
        if (provider == "PostgreSql")
        {
            var pg = new NpgsqlConnectionStringBuilder(text); if (!string.IsNullOrEmpty(pg.Password)) passwords.Add(pg.Password);
            if (pg.SslMode is not (SslMode.Disable or SslMode.Require or SslMode.VerifyFull)) throw new InvalidOperationException("Use Disable, Require or VerifyFull SSL mode explicitly.");
            return new() { Provider = provider, Server = pg.Host ?? "", Port = pg.Port, Database = pg.Database ?? "", Username = pg.Username ?? "", Password = pg.Password ?? "", Authentication = "Password", UseSqlAuthentication = true, Encrypt = pg.SslMode != SslMode.Disable, TrustServerCertificate = pg.SslMode == SslMode.Require, ConnectionTimeout = pg.Timeout };
        }
        if (provider is "MySql" or "MariaDb")
        {
            var my = new MySqlConnectionStringBuilder(text); if (!string.IsNullOrEmpty(my.Password)) passwords.Add(my.Password);
            if (my.SslMode is not (MySqlSslMode.None or MySqlSslMode.Required or MySqlSslMode.VerifyFull)) throw new InvalidOperationException("Use None, Required or VerifyFull SSL mode explicitly.");
            return new() { Provider = provider, Server = my.Server, Port = (int)my.Port, Database = my.Database, Username = my.UserID, Password = my.Password, Authentication = "Password", UseSqlAuthentication = true, Encrypt = my.SslMode != MySqlSslMode.None, TrustServerCertificate = my.SslMode == MySqlSslMode.Required, ConnectionTimeout = (int)my.ConnectionTimeout };
        }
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
    var registry = new ProviderRegistry(engine);
    var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SQLDiff");
    switch (args[0])
    {
        case "compare":
            var compared = await registry.CompareAsync(new() { Source = Connection("--source-env"), Target = Connection("--target-env") }, cancellation.Token);
            await Output(compared); return compared.DiffItems.Count == 0 ? 0 : 2;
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
            var before = await registry.CompareAsync(new() { Source = src, Target = target }, cancellation.Token);
            using (var service = new DeploymentService(engine, new AuditStore(directory)))
            {
                if (before.DiffItems.Count == 0) { Console.WriteLine("No schema differences."); return 0; }
                var native = new ProviderDeploymentService(registry, new AuditStore(directory));
                var requested = new DeploymentPlanRequest { Source = src, Target = target, ComparisonFingerprint = before.Fingerprint, SelectedItemIds = before.DiffItems.Select(i => i.Id).ToList(), AllowDataLoss = flags.Contains("--allow-data-loss") };
                var plan = src.Provider == "SqlServer" ? service.Generate(requested, cancellation.Token) : await native.GenerateAsync(requested, cancellation.Token);
                if (values.TryGetValue("--output", out var scriptPath))
                { if (File.Exists(scriptPath)) throw new InvalidOperationException("Output already exists."); await File.WriteAllTextAsync(scriptPath, plan.ConsolidatedScript); }
                var approved = new ApprovedExecutionRequest { PlanId = plan.PlanId, ScriptHash = plan.ScriptHash, Script = plan.ConsolidatedScript, TargetDatabaseConfirmation = target.Database, AcknowledgeRisk = flags.Contains("--acknowledge-risk") };
                var result = src.Provider == "SqlServer" ? service.Execute(approved, cancellation.Token) : await native.ExecuteAsync(approved, cancellation.Token);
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
