using System.Text.Json;
using SQLDiff.Api.Services;
using SQLDiff.Api.Providers;

namespace SQLDiff.Api.Migrations;

/// <summary>Shared console surface for the CLI and the single-file desktop executable.</summary>
public static class MigrationConsole
{
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken token)
    {
        try
        {
            if (args.Length == 0 || args[0] == "help")
            {
                await output.WriteLineAsync("migration assess|plan --request-env NAME; migration approve --id PLAN --approval-env NAME; migration jobs; migration status|worker|pause|abort --id JOB; migration resume|cutover --id JOB --approval-env NAME. Environment values contain JSON. Desktop: --cli migration ... [--output NEW_FILE]. Worker: --worker --job JOB. Source and target credentials never belong in command-line arguments."); return 0;
            }
            var options = new Dictionary<string, string>();
            for (int i = 1; i < args.Length; i++) { if (args[i] is not ("--request-env" or "--approval-env" or "--id") || i + 1 >= args.Length || !options.TryAdd(args[i], args[++i])) throw new InvalidOperationException("Invalid migration command options."); }
            string Required(string name) => options.GetValueOrDefault(name) ?? throw new InvalidOperationException("Missing " + name);
            T FromEnv<T>(string name) => JsonSerializer.Deserialize<T>(Environment.GetEnvironmentVariable(Required(name)) ?? throw new InvalidOperationException("JSON environment value is missing."), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidOperationException("Invalid JSON input.");
            string state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SQLDiff");
            var profiles = new ProfileService(Path.Combine(state, "profiles.json")); var providers = new ProviderRegistry(new DacComparisonEngine(profiles)); var journal = new MigrationJournal(state); var audit = new AuditStore(state); var service = new MigrationService(providers, journal, audit);
            object result;
            switch (args[0])
            {
                case "assess": result = await service.AssessAsync(FromEnv<MigrationRequest>("--request-env"), token); break;
                case "plan": result = await service.CreatePlanAsync(FromEnv<MigrationRequest>("--request-env"), token); break;
                case "approve": result = await service.ApproveAsync(Required("--id"), FromEnv<MigrationApproval>("--approval-env"), token); break;
                case "jobs": result = journal.Jobs(); break;
                case "status": result = journal.Job(Required("--id")); break;
                case "worker": return await new MigrationWorker(providers, journal, audit).RunAsync(Required("--id"), token);
                case "pause": result = service.Action(Required("--id"), "Pause"); break;
                case "abort":
                    var abortId = Required("--id"); result = service.Action(abortId, "Abort");
                    try { using var lease = journal.Lease(abortId); result = journal.Update(abortId, j => j with { State = "Aborted" }); audit.Append(MigrationService.Event(journal.PlanForJob(abortId), "MigrationAborted", "CancelledReviewRequired")); } catch (IOException) { }
                    break;
                case "resume":
                    using (journal.Lease(Required("--id")))
                    {
                        journal.Update(Required("--id"), j => MigrationStates.Active.Contains(j.State) ? j with { State = "Interrupted" } : j);
                        result = service.Action(Required("--id"), "Resume", FromEnv<MigrationApproval>("--approval-env"));
                    }
                    break;
                case "cutover": result = await new MigrationWorker(providers, journal, audit).CutoverAsync(Required("--id"), FromEnv<MigrationApproval>("--approval-env"), token); break;
                default: throw new InvalidOperationException("Unknown migration command.");
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase })); return 0;
        }
        catch (Exception) { await error.WriteLineAsync("Migration command failed. Check arguments, database prerequisites and durable job status. Sensitive database errors are not printed."); return 1; }
    }
}
