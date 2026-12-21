from pathlib import Path
import re
stage=Path(__file__).parent/'stage'
p=stage/'SQLDiff.Client/src/App.tsx'
s=p.read_text(encoding='utf-8')
n=iter(['source','target','editProfileForm.config'])
s=re.sub(r'^\s*(?:\{.*)?<option value="windows">Windows Authentication</option>.*$',lambda m:'                  {('+next(n)+'.provider || \'SqlServer\') === \'SqlServer\' && <option value="windows">Windows Authentication</option>}',s,flags=re.M)
p.write_text(s,encoding='utf-8')
p=stage/'SQLDiff.Cli/Program.cs'
s=p.read_text(encoding='utf-8').replace('using Microsoft.Data.SqlClient;','using Microsoft.Data.SqlClient;\nusing MySqlConnector;\nusing Npgsql;\nusing SQLDiff.Api.Providers;\nusing SQLDiff.Api.Migrations;')
s=s.replace('    var values = new Dictionary<string, string>', '    if (args[0] == "migration") return await MigrationConsole.RunAsync(args.Skip(1).ToArray(), Console.Out, Console.Error, CancellationToken.None);\n    var values = new Dictionary<string, string>',1)
s=s.replace('"--source-env", "--target-env",','"--source-provider", "--target-provider", "--source-env", "--target-env",',1)
s=s.replace('        var b = new SqlConnectionStringBuilder(text);','''        string provider = values.GetValueOrDefault(key == "--source-env" ? "--source-provider" : "--target-provider") ?? "SqlServer";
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
        var b = new SqlConnectionStringBuilder(text);''',1)
s=s.replace('    var directory = Path.Combine', '    var registry = new ProviderRegistry(engine);\n    var directory = Path.Combine',1)
a=s.index('        case "compare":');b=s.index('        case "compare-snapshots":',a)
s=s[:a]+'''        case "compare":
            var compared = await registry.CompareAsync(new() { Source = Connection("--source-env"), Target = Connection("--target-env") }, cancellation.Token);
            await Output(compared); return compared.DiffItems.Count == 0 ? 0 : 2;
'''+s[b:]
a=s.index('        case "deploy":');b=s.index('        default:',a)
s=s[:a]+'''        case "deploy":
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
'''+s[b:]
s=s.replace('Environment variables contain SqlClient connection strings;', 'Use --source-provider/--target-provider SqlServer|PostgreSql|MySql|MariaDb.\n            migration help — schema/data migration commands.\n            Environment variables contain provider-native connection strings;')
p.write_text(s,encoding='utf-8')
