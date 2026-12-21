using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Compare;
using Microsoft.SqlServer.Dac.Model;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services;

public sealed class DacComparisonContext : IDisposable
{
    public required SchemaComparisonResult Result { get; init; }
    public required CompareResult Comparison { get; init; }
    public required Dictionary<string, SchemaDifference> Differences { get; init; }
    public void Dispose() { Result.SourceModel.Dispose(); Result.TargetModel.Dispose(); }
}

public sealed class DacComparisonEngine(ProfileService? profiles = null)
{
    public ConnectionConfig Resolve(ConnectionConfig config)
    {
        var copy = JsonSerializer.Deserialize<ConnectionConfig>(JsonSerializer.Serialize(config))!;
        if ((copy.Provider == "SqlServer" && copy.Authentication != "Password" && !copy.UseSqlAuthentication) || !string.IsNullOrEmpty(copy.Password) || string.IsNullOrEmpty(copy.CredentialProfileId)) return copy;
        var profile = profiles?.GetAll().Profiles.SingleOrDefault(p => p.Id == copy.CredentialProfileId);
        if (profile == null || !profile.RememberPassword || profile.Config.Provider != copy.Provider || profile.Config.Port != copy.Port || profile.Config.Authentication != copy.Authentication || profile.Config.Encrypt != copy.Encrypt || profile.Config.TrustServerCertificate != copy.TrustServerCertificate || profile.Config.Server != copy.Server || profile.Config.Database != copy.Database || profile.Config.Username != copy.Username || (copy.Provider == "SqlServer" && copy.Authentication != "Password" && !profile.Config.UseSqlAuthentication))
            throw new InvalidOperationException("The saved credential does not match this connection. Select a matching profile or enter its password.");
        copy.Password = profile.Config.Password;
        return copy;
    }

    public static DacDeployOptions Options(bool allowDataLoss = false) => new()
    {
        BlockOnPossibleDataLoss = !allowDataLoss,
        AllowTableRecreation = false,
        IncludeTransactionalScripts = true,
        VerifyDeployment = true,
        TreatVerificationErrorsAsWarnings = false,
        DropObjectsNotInSource = true,
        ScriptDatabaseOptions = false,
        IgnorePermissions = true,
        IgnoreRoleMembership = true,
        IgnoreLoginSids = true,
        IgnoreUserSettingsObjects = true,
        IgnoreColumnOrder = true,
        ExcludeObjectTypes = [ObjectType.Users, ObjectType.Logins, ObjectType.Permissions, ObjectType.RoleMembership, ObjectType.DatabaseRoles, ObjectType.DatabaseOptions, ObjectType.Files, ObjectType.Filegroups],
        IgnoreFileAndLogFilePath = true, IgnoreFileSize = true, IgnoreFilegroupPlacement = true,
        CommandTimeout = 120,
        LongRunningCommandTimeout = 300
    };

    public DacComparisonContext Open(ConnectionConfig source, ConnectionConfig target, bool allowDataLoss, CancellationToken cancellation)
    {
        if (string.Equals(source.Server, target.Server, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(source.Database, target.Database, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Source and target must be different databases.");
        DacServices.DisableTelemetry();
        source = Resolve(source); target = Resolve(target);
        var comparison = new SchemaComparison(new SchemaCompareDatabaseEndpoint(source.ToConnectionString()), new SchemaCompareDatabaseEndpoint(target.ToConnectionString()))
            { Options = Options(allowDataLoss) };
        var result = comparison.Compare(cancellation);
        if (!result.IsValid)
        {
            var error = string.Join("; ", result.GetErrors().Select(e => e.ToString()));
            result.SourceModel?.Dispose(); result.TargetModel?.Dispose();
            throw new InvalidOperationException("DacFx could not compare the schemas: " + error);
        }
        try { return Describe(result); }
        catch { result.SourceModel.Dispose(); result.TargetModel.Dispose(); throw; }
    }


    public DacComparisonContext OpenSnapshots(string sourceFile, string targetFile, CancellationToken cancellation)
    {
        DacServices.DisableTelemetry();
        if (!File.Exists(sourceFile) || !File.Exists(targetFile)) throw new InvalidOperationException("Both schema snapshot files are required.");
        var compare = new SchemaComparison(new SchemaCompareDacpacEndpoint(Path.GetFullPath(sourceFile)), new SchemaCompareDacpacEndpoint(Path.GetFullPath(targetFile))) { Options = Options() };
        var result = compare.Compare(cancellation);
        if (!result.IsValid) { result.SourceModel?.Dispose(); result.TargetModel?.Dispose(); throw new InvalidOperationException("Snapshot comparison failed. Check that both files are valid compatible DACPAC snapshots."); }
        try { return Describe(result); } catch { result.SourceModel.Dispose(); result.TargetModel.Dispose(); throw; }
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static bool InScope(string type) => !new[] { "File", "Filegroup", "LogFile", "SqlFile", "SqlFilegroup", "User", "Login", "Permission", "RoleMembership", "DatabaseRole", "DatabaseOptions" }.Contains(type, StringComparer.OrdinalIgnoreCase);
    private static string Id(string type, string name) => "dac_" + Hash(type + ":" + name);

    public static DacComparisonContext Describe(SchemaComparisonResult result)
    {
        var comparison = new CompareResult { SourceVersion = result.SourceModel.Version.ToString(), TargetVersion = result.TargetModel.Version.ToString() };
        var differences = new Dictionary<string, SchemaDifference>(StringComparer.Ordinal);
        foreach (var difference in result.Differences)
        {
            var obj = difference.SourceObject ?? difference.TargetObject;
            string name = obj?.Name.ToString() ?? difference.Name;
            string type = obj?.ObjectType.Name ?? "Database property";
            if (!InScope(type)) continue;
            string id = Id(type, name);
            // Property nodes belong to their root object. Never overwrite two distinct differences.
            if (!differences.TryAdd(id, difference)) throw new InvalidOperationException("Ambiguous DacFx difference: " + name);
            var status = difference.UpdateAction == SchemaUpdateAction.Add ? DiffStatus.OnlyInSource :
                difference.UpdateAction == SchemaUpdateAction.Delete ? DiffStatus.OnlyInTarget : DiffStatus.Different;
            string source = difference.SourceObject == null ? "" : result.GetDiffEntrySourceScript(difference) ?? "";
            string target = difference.TargetObject == null ? "" : result.GetDiffEntryTargetScript(difference) ?? "";
            bool existingTable = type == "Table" && status != DiffStatus.OnlyInSource;
            comparison.DiffItems.Add(new DiffItem
            {
                Id = id, Name = name, Type = type == "Procedure" ? "Stored Procedure" : type,
                Status = status, SourceDdl = source, TargetDdl = target,
                RiskLevel = status == DiffStatus.OnlyInTarget || existingTable ? RiskLevel.High : status == DiffStatus.Different ? RiskLevel.Medium : RiskLevel.Low,
                RiskReasons = [status == DiffStatus.OnlyInTarget ? "Drops an existing object. Review dependencies and backup requirements." : existingTable ? "Changes an existing table. DacFx validation and data checks are required." : "Review the generated DacFx deployment plan before applying changes."]
            });
        }
        // Fingerprint full model scripts, including unchanged dependencies; omit SQLCMD headers and timestamps.
        static string ModelText(TSqlModel model) => string.Join("\n", model.GetObjects(DacQueryScopes.UserDefined)
            .Where(o => InScope(o.ObjectType.Name))
            .Select(o => o.TryGetScript(out var script) ? o.ObjectType.Name + ":" + o.Name + ":" + SqlDefinitionNormalizer.Normalize(script) : o.ObjectType.Name + ":" + o.Name)
            .OrderBy(s => s, StringComparer.Ordinal));
        comparison.Fingerprint = Hash(ModelText(result.SourceModel) + "\nTARGET\n" + ModelText(result.TargetModel));
        comparison.DiffItems = comparison.DiffItems.OrderBy(i => i.Type).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();
        comparison.Summary = $"{comparison.DiffItems.Count} schema differences found by Microsoft DacFx.";
        return new() { Result = result, Comparison = comparison, Differences = differences };
    }

    public static List<string> Select(DacComparisonContext context, IReadOnlyCollection<string> selected)
    {
        if (selected.Count == 0 || selected.Count != selected.Distinct().Count() || selected.Any(id => !context.Differences.ContainsKey(id)))
            throw new InvalidOperationException("Select valid changed objects from a current comparison.");
        // DacFx maintains dependency closure. Re-include requested objects after excluding the others.
        foreach (var pair in context.Differences.Where(p => !selected.Contains(p.Key)))
            if (pair.Value.IsExcludable) context.Result.Exclude(pair.Value);
        foreach (var id in selected) context.Result.Include(context.Differences[id]);
        static bool Included(SchemaDifference d) => d.Included || d.Children.Any(Included);
        var included = context.Differences.Where(p => Included(p.Value)).Select(p => p.Key).ToList();
        if (selected.Any(id => !included.Contains(id))) throw new InvalidOperationException("DacFx could not include all requested changes. Review their dependencies.");
        return included;
    }
}
