using System.Data.Common;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Providers;

public sealed class ProviderRegistry(DacComparisonEngine credentials)
{
    public IDatabaseProvider Get(string id) { ProviderIds.Validate(id); return new RelationalProvider(id); }
    public ConnectionConfig Resolve(ConnectionConfig config)
    {
        ProviderIds.Validate(config.Provider);
        if (config.Port is < 1 or > 65535 || config.ConnectionTimeout is < 1 or > 300) throw new InvalidOperationException("Port or connection timeout is outside the supported range.");
        if (config.Authentication is not ("Legacy" or "Password" or "Integrated")) throw new InvalidOperationException("Unsupported authentication mode.");
        if (config.Provider != ProviderIds.SqlServer && (config.Authentication == "Integrated" || !config.UseSqlAuthentication))
            throw new InvalidOperationException("This provider currently requires password authentication.");
        if (config.Authentication == "Integrated" && config.UseSqlAuthentication) throw new InvalidOperationException("Conflicting authentication settings.");
        return credentials.Resolve(config);
    }
    public async Task<DbCatalog> DiscoverAsync(ConnectionConfig config, CancellationToken token) => await Get(config.Provider).DiscoverAsync(Resolve(config), token);
    public async Task<CompareResult> CompareAsync(CompareRequest request, CancellationToken token)
    {
        if (request.Source.Provider != request.Target.Provider) throw new InvalidOperationException("Use migration assessment for cross-engine work.");
        if (request.Source.Provider == ProviderIds.SqlServer) { using var context = credentials.Open(request.Source, request.Target, false, token); return context.Comparison; }
        if (Identity(request.Source) == Identity(request.Target)) throw new InvalidOperationException("Source and target must be different databases.");
        var source = await DiscoverAsync(request.Source, token); var target = await DiscoverAsync(request.Target, token);
        if (source.InstanceIdentity.Length > 0 && source.InstanceIdentity == target.InstanceIdentity && source.Database == target.Database) throw new InvalidOperationException("Both connections resolve to the same database.");
        return Compare(source, target);
    }
    public static string Identity(ConnectionConfig c) => $"{c.Provider}|{c.Server.ToUpperInvariant()}|{c.Port}|{c.Database}";
    public static CompareResult Compare(DbCatalog source, DbCatalog target)
    {
        var result = new CompareResult { Fingerprint = DacComparisonEngine.Hash(source.Fingerprint + target.Fingerprint), SourceVersion = source.Version, TargetVersion = target.Version };
        bool mysql = source.Provider is ProviderIds.MySql or ProviderIds.MariaDb;
        string Key(DbTable t) => mysql ? t.Name : t.Key;
        string Shape(DbTable? t, string database) => t == null ? "" : System.Text.Json.JsonSerializer.Serialize(new {
            Schema = mysql && t.Schema == database ? "$database" : t.Schema, t.Name, t.Columns, t.PrimaryKey, t.Constraints, t.Indexes, t.Unsupported, t.StorageEngine,
            ForeignKeys = t.ForeignKeys.Select(f => f with { ReferencedSchema = mysql && f.ReferencedSchema == database ? "$database" : f.ReferencedSchema }),
            CreateSql = mysql ? t.CreateSql.Replace("`" + database.Replace("`", "``") + "`.", "`$database`.", StringComparison.Ordinal) : t.CreateSql });
        var left = source.Tables.ToDictionary(Key, StringComparer.Ordinal); var right = target.Tables.ToDictionary(Key, StringComparer.Ordinal);
        foreach (var key in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
        {
            left.TryGetValue(key, out var a); right.TryGetValue(key, out var b);
            if (Shape(a, source.Database) == Shape(b, target.Database)) continue;
            result.DiffItems.Add(new() { Id = DacComparisonEngine.Hash(source.Provider + ":table:" + key), Name = key, Type = "Table", SourceDdl = a?.CreateSql ?? "", TargetDdl = b?.CreateSql ?? "",
                Status = a == null ? DiffStatus.OnlyInTarget : b == null ? DiffStatus.OnlyInSource : DiffStatus.Different,
                RiskLevel = b == null ? RiskLevel.Low : RiskLevel.High,
                RiskReasons = [b == null ? "New table; inspect dependencies and provider capability checks." : "Existing table changes require manual review; automated rebuild and destructive changes are blocked."] });
        }
        foreach (var key in source.CodeObjects.Select(o => (o.Schema, o.Name, o.Kind)).Union(target.CodeObjects.Select(o => (o.Schema, o.Name, o.Kind))))
        {
            var a = source.CodeObjects.SingleOrDefault(o => (o.Schema, o.Name, o.Kind) == key); var b = target.CodeObjects.SingleOrDefault(o => (o.Schema, o.Name, o.Kind) == key);
            if (a == b) continue;
            result.DiffItems.Add(new() { Id = DacComparisonEngine.Hash(source.Provider + ":code:" + key), Name = key.Schema + "." + key.Name, Type = key.Kind, SourceDdl = a?.Definition ?? "", TargetDdl = b?.Definition ?? "", Status = a == null ? DiffStatus.OnlyInTarget : b == null ? DiffStatus.OnlyInSource : DiffStatus.Different, RiskLevel = RiskLevel.High, RiskReasons = ["Database code is reported for manual review; automated deployment is blocked."] });
        }
        result.Summary = $"{result.DiffItems.Count} differences. Unsupported changes are blocked during planning.";
        return result;
    }
}

public sealed class RelationalProvider(string id) : IDatabaseProvider
{
    public string Id => id;
    public bool TransactionalDdl => id is ProviderIds.SqlServer or ProviderIds.PostgreSql;
    public string Quote(string name)
    {
        if (string.IsNullOrEmpty(name) || name.IndexOf('\0') >= 0) throw new InvalidOperationException("Invalid database identifier.");
        return id == ProviderIds.SqlServer ? "[" + name.Replace("]", "]]") + "]" : id == ProviderIds.PostgreSql ? "\"" + name.Replace("\"", "\"\"") + "\"" : "`" + name.Replace("`", "``") + "`";
    }
    public DbConnection CreateConnection(ConnectionConfig config)
    {
        if (config.Provider != id) throw new InvalidOperationException("Provider and connection do not match.");
        if (id == ProviderIds.SqlServer) return new SqlConnection(config.ToConnectionString());
        if (id == ProviderIds.PostgreSql) return new NpgsqlConnection(new NpgsqlConnectionStringBuilder { Host = config.Server, Port = config.Port ?? 5432, Database = config.Database, Username = config.Username, Password = config.Password,
            SslMode = !config.Encrypt ? SslMode.Disable : config.TrustServerCertificate ? SslMode.Require : SslMode.VerifyFull, Timeout = config.ConnectionTimeout, IncludeErrorDetail = false }.ConnectionString);
        return new MySqlConnection(new MySqlConnectionStringBuilder { Server = config.Server, Port = (uint)(config.Port ?? 3306), Database = config.Database, UserID = config.Username, Password = config.Password,
            SslMode = !config.Encrypt ? MySqlSslMode.None : config.TrustServerCertificate ? MySqlSslMode.Required : MySqlSslMode.VerifyFull, ConnectionTimeout = (uint)config.ConnectionTimeout, AllowUserVariables = false, AllowLoadLocalInfile = false, DateTimeKind = MySqlDateTimeKind.Unspecified }.ConnectionString);
    }
    public async Task<IReadOnlyList<string>> DatabasesAsync(ConnectionConfig config, CancellationToken token)
    {
        await using var connection = CreateConnection(config); await connection.OpenAsync(token);
        var rows = await connection.RowsAsync(id == ProviderIds.SqlServer ? "SELECT name FROM sys.databases WHERE HAS_DBACCESS(name)=1 ORDER BY name" : id == ProviderIds.PostgreSql ? "SELECT datname AS name FROM pg_database WHERE datallowconn AND has_database_privilege(datname,'CONNECT') ORDER BY datname" : "SHOW DATABASES", token);
        return rows.Select(r => r.Values.First()?.ToString() ?? "").ToList();
    }
    public Task<DbCatalog> DiscoverAsync(ConnectionConfig config, CancellationToken token) => CatalogReader.ReadAsync(this, config, token);
}
