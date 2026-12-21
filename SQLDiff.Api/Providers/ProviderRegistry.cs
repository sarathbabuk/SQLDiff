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
    public static bool IsViewDefinitionError(Exception ex) =>
        ex.Message.Contains("View Definition permission", StringComparison.OrdinalIgnoreCase);

    public async Task<CompareResult> CompareAsync(CompareRequest request, CancellationToken token)
    {
        if (request.Source.Provider != request.Target.Provider) throw new InvalidOperationException("Use migration assessment for cross-engine work.");
        if (request.Source.Provider == ProviderIds.SqlServer)
        {
            try
            {
                using var context = credentials.Open(request.Source, request.Target, false, token);
                return context.Comparison;
            }
            catch (InvalidOperationException ex) when (IsViewDefinitionError(ex))
            {
                var sqlSource = await DiscoverAsync(request.Source, token);
                var sqlTarget = await DiscoverAsync(request.Target, token);
                var fallback = Compare(sqlSource, sqlTarget);
                int changed = fallback.DiffItems.Count(i => i.Status != DiffStatus.Identical);
                fallback.Summary = $"{changed} table differences across {fallback.DiffItems.Count} tables (limited metadata: VIEW DEFINITION not granted; CHECK/DEFAULT/computed expressions and code bodies omitted).";
                return fallback;
            }
        }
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
        bool isSqlServer = source.Provider == ProviderIds.SqlServer;
        var sqlProvider = isSqlServer ? new RelationalProvider(ProviderIds.SqlServer) : null;
        string Key(DbTable t) => mysql ? t.Name : t.Key;
        string Shape(DbTable? t, string database) => t == null ? "" : System.Text.Json.JsonSerializer.Serialize(new {
            Schema = mysql && t.Schema == database ? "$database" : t.Schema, t.Name,
            Columns = isSqlServer
                ? t.Columns.Select(c => c with { Ordinal = 0, DefaultConstraintName = null }).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                : t.Columns.Select(c => c with { DefaultConstraintName = null }),
            t.PrimaryKey,
            Constraints = isSqlServer ? t.Constraints.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).AsEnumerable() : t.Constraints,
            Indexes = isSqlServer ? t.Indexes.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).AsEnumerable() : t.Indexes,
            Unsupported = isSqlServer ? t.Unsupported.Order(StringComparer.Ordinal).AsEnumerable() : t.Unsupported,
            t.StorageEngine,
            ForeignKeys = (isSqlServer ? t.ForeignKeys.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase) : t.ForeignKeys.AsEnumerable())
                .Select(f => f with { ReferencedSchema = mysql && f.ReferencedSchema == database ? "$database" : f.ReferencedSchema }),
            CreateSql = isSqlServer ? "" : mysql ? t.CreateSql.Replace("`" + database.Replace("`", "``") + "`.", "`$database`.", StringComparison.Ordinal) : t.CreateSql });
        var left = source.Tables.ToDictionary(Key, StringComparer.Ordinal); var right = target.Tables.ToDictionary(Key, StringComparer.Ordinal);
        foreach (var key in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
        {
            left.TryGetValue(key, out var a); right.TryGetValue(key, out var b);
            if (Shape(a, source.Database) == Shape(b, target.Database))
            {
                if (isSqlServer && a != null)
                {
                    result.DiffItems.Add(new() { Id = DacComparisonEngine.Hash(source.Provider + ":table:" + key), Name = key, Type = "Table", SourceDdl = a.CreateSql, TargetDdl = b?.CreateSql ?? "",
                        Status = DiffStatus.Identical, RiskLevel = RiskLevel.None });
                }
                continue;
            }
            var status = a == null ? DiffStatus.OnlyInTarget : b == null ? DiffStatus.OnlyInSource : DiffStatus.Different;
            string syncScript = "";
            var reasons = new List<string>();
            if (isSqlServer && sqlProvider != null)
            {
                if (status == DiffStatus.OnlyInSource && a != null)
                {
                    syncScript = a.CreateSql;
                    reasons.Add("New table; review columns and foreign-key dependencies.");
                }
                else if (status == DiffStatus.OnlyInTarget && b != null)
                {
                    syncScript = $"IF OBJECT_ID(N'{sqlProvider.Qualified(b).Replace("'", "''")}', N'U') IS NOT NULL\n    DROP TABLE {sqlProvider.Qualified(b)};";
                    reasons.Add("Table exists only in target; dropping deletes all rows.");
                }
                else if (status == DiffStatus.Different && a != null && b != null)
                {
                    syncScript = BuildSqlServerTableAlterScript(sqlProvider, a, b, reasons);
                }
            }
            else
            {
                reasons.Add(b == null ? "New table; inspect dependencies and provider capability checks." : "Existing table changes require manual review; automated rebuild and destructive changes are blocked.");
            }
            result.DiffItems.Add(new() { Id = DacComparisonEngine.Hash(source.Provider + ":table:" + key), Name = key, Type = "Table", SourceDdl = a?.CreateSql ?? "", TargetDdl = b?.CreateSql ?? "",
                SyncScript = syncScript, Status = status, RiskLevel = b == null ? RiskLevel.Low : RiskLevel.High, RiskReasons = reasons });
        }
        foreach (var key in source.CodeObjects.Select(o => (o.Schema, o.Name, o.Kind)).Union(target.CodeObjects.Select(o => (o.Schema, o.Name, o.Kind))))
        {
            var a = source.CodeObjects.SingleOrDefault(o => (o.Schema, o.Name, o.Kind) == key); var b = target.CodeObjects.SingleOrDefault(o => (o.Schema, o.Name, o.Kind) == key);
            if (a == b)
            {
                if (isSqlServer && a != null)
                {
                    result.DiffItems.Add(new() { Id = DacComparisonEngine.Hash(source.Provider + ":code:" + key), Name = key.Schema + "." + key.Name, Type = key.Kind, SourceDdl = a.Definition, TargetDdl = b?.Definition ?? "", Status = DiffStatus.Identical, RiskLevel = RiskLevel.None });
                }
                continue;
            }
            result.DiffItems.Add(new() { Id = DacComparisonEngine.Hash(source.Provider + ":code:" + key), Name = key.Schema + "." + key.Name, Type = key.Kind, SourceDdl = a?.Definition ?? "", TargetDdl = b?.Definition ?? "", Status = a == null ? DiffStatus.OnlyInTarget : b == null ? DiffStatus.OnlyInSource : DiffStatus.Different, RiskLevel = RiskLevel.High, RiskReasons = ["Database code is reported for manual review; automated deployment is blocked."] });
        }
        result.Summary = $"{result.DiffItems.Count(i => i.Status != DiffStatus.Identical)} differences. Unsupported changes are blocked during planning.";
        return result;
    }

    public static string BuildSqlServerTableAlterScript(IDatabaseProvider provider, DbTable source, DbTable target, List<string> reasons)
    {
        var statements = new List<string>();
        string tableName = provider.Qualified(source);
        string tableLit = tableName.Replace("'", "''");
        var srcCols = source.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var tgtCols = target.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);

        string DropDefaultConstraintSql(DbColumn tgtCol) => !string.IsNullOrWhiteSpace(tgtCol.DefaultConstraintName)
            ? $"IF EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'{tgtCol.DefaultConstraintName.Replace("'", "''")}' AND parent_object_id = OBJECT_ID(N'{tableLit}'))\n    ALTER TABLE {tableName} DROP CONSTRAINT {provider.Quote(tgtCol.DefaultConstraintName)};"
            : $"EXEC sp_executesql N'DECLARE @dfName sysname = (SELECT dc.name FROM sys.default_constraints dc JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id WHERE dc.parent_object_id = OBJECT_ID(@t) AND c.name = @c); IF @dfName IS NOT NULL BEGIN DECLARE @sql nvarchar(max) = N''ALTER TABLE '' + @t + N'' DROP CONSTRAINT '' + QUOTENAME(@dfName) + N'';''; EXEC sp_executesql @sql; END', N'@t nvarchar(512), @c sysname', N'{tableLit}', N'{tgtCol.Name.Replace("'", "''")}';";

        static string AddDefaultConstraintSql(IDatabaseProvider p, string tblName, string tblLit, DbColumn col)
        {
            string colLit = col.Name.Replace("'", "''");
            string constraintClause = !string.IsNullOrWhiteSpace(col.DefaultConstraintName) ? $"CONSTRAINT {p.Quote(col.DefaultConstraintName)} " : "";
            return $"IF NOT EXISTS (SELECT 1 FROM sys.default_constraints dc JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id WHERE dc.parent_object_id = OBJECT_ID(N'{tblLit}') AND c.name = N'{colLit}')\n    ALTER TABLE {tblName} ADD {constraintClause}DEFAULT {col.Default} FOR {p.Quote(col.Name)};";
        }

        var affectedCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var col in source.Columns)
        {
            if (tgtCols.TryGetValue(col.Name, out var tgtCol) &&
                (!string.Equals(col.NativeType, tgtCol.NativeType, StringComparison.OrdinalIgnoreCase)
                 || col.Nullable != tgtCol.Nullable
                 || !string.Equals(col.Collation ?? "", tgtCol.Collation ?? "", StringComparison.OrdinalIgnoreCase)))
            {
                affectedCols.Add(col.Name);
            }
        }
        foreach (var col in target.Columns)
        {
            if (!srcCols.ContainsKey(col.Name))
                affectedCols.Add(col.Name);
        }

        bool IndexUsesAffectedColumn(DbIndex ix)
        {
            string raw = ix.Definition;
            int whereIdx = raw.IndexOf("|WHERE:", StringComparison.OrdinalIgnoreCase);
            if (whereIdx >= 0) raw = raw[..whereIdx];
            else if (raw.EndsWith("|FILTERED", StringComparison.OrdinalIgnoreCase)) raw = raw[..^9];
            int incIdx = raw.IndexOf("|INCLUDE:", StringComparison.OrdinalIgnoreCase);
            string keyPart = incIdx >= 0 ? raw[..incIdx] : raw;
            string incPart = incIdx >= 0 ? raw[(incIdx + 9)..] : "";
            return keyPart.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Concat(incPart.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .Any(c => affectedCols.Contains(c));
        }

        var srcFks = source.ForeignKeys.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var tgtFks = target.ForeignKeys.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        static string FkSig(DbForeignKey f) => $"{string.Join(",", f.Columns)}->{f.ReferencedSchema}.{f.ReferencedTable}({string.Join(",", f.ReferencedColumns)})|{f.UpdateRule}|{f.DeleteRule}";
        var recreatedFks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fk in target.ForeignKeys)
        {
            bool changed = !srcFks.TryGetValue(fk.Name, out var srcFk) || !string.Equals(FkSig(fk), FkSig(srcFk), StringComparison.OrdinalIgnoreCase);
            bool dependent = srcFks.ContainsKey(fk.Name) && fk.Columns.Any(c => affectedCols.Contains(c));
            if (changed || dependent)
            {
                statements.Add($"IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'{fk.Name.Replace("'", "''")}' AND parent_object_id = OBJECT_ID(N'{tableLit}'))\n    ALTER TABLE {tableName} DROP CONSTRAINT {provider.Quote(fk.Name)};");
                if (changed) reasons.Add($"Drop foreign key {fk.Name}.");
                else recreatedFks.Add(fk.Name);
            }
        }

        var srcIx = source.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var tgtIx = target.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var recreatedIx = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ix in target.Indexes)
        {
            bool changed = !srcIx.TryGetValue(ix.Name, out var sIx) || sIx.Unique != ix.Unique || !string.Equals(sIx.Definition, ix.Definition, StringComparison.OrdinalIgnoreCase);
            bool dependent = srcIx.ContainsKey(ix.Name) && IndexUsesAffectedColumn(ix);
            if (changed || dependent)
            {
                statements.Add($"IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'{ix.Name.Replace("'", "''")}' AND object_id = OBJECT_ID(N'{tableLit}'))\n    DROP INDEX {provider.Quote(ix.Name)} ON {tableName};");
                if (changed) reasons.Add($"Drop index {ix.Name}.");
                else recreatedIx.Add(ix.Name);
            }
        }

        var srcChecks = source.Constraints.Where(c => string.Equals(c.Kind, "CHECK", StringComparison.OrdinalIgnoreCase)).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var tgtChecks = target.Constraints.Where(c => string.Equals(c.Kind, "CHECK", StringComparison.OrdinalIgnoreCase)).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var chk in tgtChecks.Values)
        {
            bool changed = !srcChecks.TryGetValue(chk.Name, out var srcChk)
                || (!string.IsNullOrWhiteSpace(chk.Definition) && !string.IsNullOrWhiteSpace(srcChk.Definition) && !string.Equals(chk.Definition, srcChk.Definition, StringComparison.OrdinalIgnoreCase));
            if (changed)
            {
                statements.Add($"IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'{chk.Name.Replace("'", "''")}' AND parent_object_id = OBJECT_ID(N'{tableLit}'))\n    ALTER TABLE {tableName} DROP CONSTRAINT {provider.Quote(chk.Name)};");
                reasons.Add($"Drop check constraint {chk.Name}.");
            }
        }

        bool pkChanged = !source.PrimaryKey.SequenceEqual(target.PrimaryKey, StringComparer.OrdinalIgnoreCase);
        bool pkDependent = !pkChanged && target.PrimaryKey.Any(c => affectedCols.Contains(c));
        if ((pkChanged || pkDependent) && target.PrimaryKey.Count > 0)
        {
            statements.Add(!string.IsNullOrWhiteSpace(target.PrimaryKeyName)
                ? $"IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'{target.PrimaryKeyName.Replace("'", "''")}' AND parent_object_id = OBJECT_ID(N'{tableLit}'))\n    ALTER TABLE {tableName} DROP CONSTRAINT {provider.Quote(target.PrimaryKeyName)};"
                : $"EXEC sp_executesql N'DECLARE @pkName sysname = (SELECT name FROM sys.key_constraints WHERE type = ''PK'' AND parent_object_id = OBJECT_ID(@t)); IF @pkName IS NOT NULL BEGIN DECLARE @sql nvarchar(max) = N''ALTER TABLE '' + @t + N'' DROP CONSTRAINT '' + QUOTENAME(@pkName) + N'';''; EXEC sp_executesql @sql; END', N'@t nvarchar(512)', N'{tableLit}';");
            if (pkChanged)
            {
                reasons.Add(source.PrimaryKey.Count == 0
                    ? $"Drop primary key ({string.Join(", ", target.PrimaryKey)})."
                    : $"Replace primary key ({string.Join(", ", target.PrimaryKey)} -> {string.Join(", ", source.PrimaryKey)}).");
            }
        }

        foreach (var col in target.Columns)
        {
            if (!srcCols.ContainsKey(col.Name) && (!string.IsNullOrWhiteSpace(col.Default) || !string.IsNullOrWhiteSpace(col.DefaultConstraintName)))
                statements.Add(DropDefaultConstraintSql(col));
        }
        foreach (var col in source.Columns)
        {
            if (tgtCols.TryGetValue(col.Name, out var tgtCol) && !string.Equals(col.Default ?? "", tgtCol.Default ?? "", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(tgtCol.Default))
            {
                statements.Add(DropDefaultConstraintSql(tgtCol));
                if (string.IsNullOrWhiteSpace(col.Default))
                    reasons.Add($"Drop default constraint on {col.Name}.");
            }
        }

        var postColumnDefaults = new List<string>();
        foreach (var col in source.Columns)
        {
            string colLit = col.Name.Replace("'", "''");
            if (!tgtCols.TryGetValue(col.Name, out var tgtCol))
            {
                string identity = col.Identity ? $" IDENTITY({(string.IsNullOrEmpty(col.IdentitySeed) ? "1" : col.IdentitySeed)},{(string.IsNullOrEmpty(col.IdentityIncrement) ? "1" : col.IdentityIncrement)})" : "";
                string defaultClause = !string.IsNullOrWhiteSpace(col.Default) && string.IsNullOrWhiteSpace(col.Generated) ? $" DEFAULT {col.Default}" : "";
                statements.Add($"IF COL_LENGTH(N'{tableLit}', N'{colLit}') IS NULL\n    ALTER TABLE {tableName} ADD {provider.Quote(col.Name)} {col.NativeType}{identity}{defaultClause}{(col.Nullable ? " NULL" : " NOT NULL")};");
                reasons.Add($"Add column {col.Name}.");
            }
            else
            {
                bool typeOrNullChanged = !string.Equals(col.NativeType, tgtCol.NativeType, StringComparison.OrdinalIgnoreCase) || col.Nullable != tgtCol.Nullable;
                bool collationChanged = !string.Equals(col.Collation ?? "", tgtCol.Collation ?? "", StringComparison.OrdinalIgnoreCase);
                if (typeOrNullChanged || collationChanged)
                {
                    string collateClause = collationChanged && !string.IsNullOrWhiteSpace(col.Collation) ? $" COLLATE {col.Collation}" : "";
                    statements.Add($"IF COL_LENGTH(N'{tableLit}', N'{colLit}') IS NOT NULL\n    ALTER TABLE {tableName} ALTER COLUMN {provider.Quote(col.Name)} {col.NativeType}{collateClause}{(col.Nullable ? " NULL" : " NOT NULL")};");
                    if (typeOrNullChanged)
                        reasons.Add($"Alter column {col.Name} ({tgtCol.NativeType} {(tgtCol.Nullable ? "NULL" : "NOT NULL")} -> {col.NativeType} {(col.Nullable ? "NULL" : "NOT NULL")}).");
                    if (collationChanged)
                        reasons.Add($"Alter column {col.Name} collation ({tgtCol.Collation ?? "default"} -> {col.Collation ?? "default"}).");
                }
                if (!string.Equals(col.Default ?? "", tgtCol.Default ?? "", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(col.Default) && string.IsNullOrWhiteSpace(col.Generated))
                {
                    postColumnDefaults.Add(AddDefaultConstraintSql(provider, tableName, tableLit, col));
                    reasons.Add($"Set default on {col.Name} ({col.Default}).");
                }
            }
        }
        foreach (var col in target.Columns)
        {
            if (!srcCols.ContainsKey(col.Name))
            {
                string colLit = col.Name.Replace("'", "''");
                statements.Add($"IF COL_LENGTH(N'{tableLit}', N'{colLit}') IS NOT NULL\n    ALTER TABLE {tableName} DROP COLUMN {provider.Quote(col.Name)};");
                reasons.Add($"Drop column {col.Name} (data loss).");
            }
        }
        statements.AddRange(postColumnDefaults);

        if ((pkChanged || pkDependent) && source.PrimaryKey.Count > 0)
        {
            string? pkNameToUse = !string.IsNullOrWhiteSpace(source.PrimaryKeyName) ? source.PrimaryKeyName : target.PrimaryKeyName;
            string pkConstraint = !string.IsNullOrWhiteSpace(pkNameToUse) ? $"CONSTRAINT {provider.Quote(pkNameToUse)} " : "";
            statements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE type = 'PK' AND parent_object_id = OBJECT_ID(N'{tableLit}'))\n    ALTER TABLE {tableName} ADD {pkConstraint}PRIMARY KEY ({string.Join(", ", source.PrimaryKey.Select(provider.Quote))});");
            if (pkChanged && target.PrimaryKey.Count == 0)
                reasons.Add($"Add primary key ({string.Join(", ", source.PrimaryKey)}).");
        }

        foreach (var chk in srcChecks.Values)
        {
            bool changed = !tgtChecks.TryGetValue(chk.Name, out var tgtChk)
                || (!string.IsNullOrWhiteSpace(chk.Definition) && !string.IsNullOrWhiteSpace(tgtChk.Definition) && !string.Equals(chk.Definition, tgtChk.Definition, StringComparison.OrdinalIgnoreCase));
            if (changed)
            {
                if (!string.IsNullOrWhiteSpace(chk.Definition))
                {
                    statements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'{chk.Name.Replace("'", "''")}' AND parent_object_id = OBJECT_ID(N'{tableLit}'))\n    ALTER TABLE {tableName} ADD CONSTRAINT {provider.Quote(chk.Name)} CHECK {chk.Definition};");
                    reasons.Add($"Add check constraint {chk.Name}.");
                }
                else
                {
                    reasons.Add($"Check constraint {chk.Name} differs, but its definition is hidden without VIEW DEFINITION permission; review manually.");
                }
            }
        }

        foreach (var ix in source.Indexes)
        {
            bool changed = !tgtIx.TryGetValue(ix.Name, out var tIx) || tIx.Unique != ix.Unique || !string.Equals(tIx.Definition, ix.Definition, StringComparison.OrdinalIgnoreCase);
            if (changed || recreatedIx.Contains(ix.Name))
            {
                if (ix.Definition.EndsWith("|FILTERED", StringComparison.OrdinalIgnoreCase))
                {
                    reasons.Add($"Filtered index {ix.Name} definition is hidden without VIEW DEFINITION permission; review manually.");
                    continue;
                }
                statements.Add(CatalogReader.BuildSqlIndexCreate(provider, source, ix));
                if (changed)
                {
                    reasons.Add($"Create index {ix.Name}.");
                    bool targetWasFiltered = tgtIx.TryGetValue(ix.Name, out var oldIx)
                        && (oldIx.Definition.Contains("|WHERE:", StringComparison.OrdinalIgnoreCase) || oldIx.Definition.EndsWith("|FILTERED", StringComparison.OrdinalIgnoreCase));
                    bool sourceIsUnfiltered = !ix.Definition.Contains("|WHERE:", StringComparison.OrdinalIgnoreCase) && !ix.Definition.EndsWith("|FILTERED", StringComparison.OrdinalIgnoreCase);
                    if (ix.Unique && targetWasFiltered && sourceIsUnfiltered)
                        reasons.Add($"Unique index {ix.Name} replaces a filtered index; existing duplicate or NULL rows in target will fail index creation.");
                }
            }
        }

        foreach (var fk in source.ForeignKeys)
        {
            bool changed = !tgtFks.TryGetValue(fk.Name, out var tgtFk) || !string.Equals(FkSig(fk), FkSig(tgtFk), StringComparison.OrdinalIgnoreCase);
            if (changed || recreatedFks.Contains(fk.Name))
            {
                statements.Add(CatalogReader.BuildSqlForeignKeyAdd(provider, source, fk));
                if (changed) reasons.Add($"Add foreign key {fk.Name} -> {fk.ReferencedSchema}.{fk.ReferencedTable}.");
            }
        }

        if (statements.Count == 0 && reasons.Count == 0)
        {
            if (source.Columns.Any(c => tgtCols.TryGetValue(c.Name, out var t) && c.Ordinal != t.Ordinal))
                reasons.Add("Column order differs (table rebuild is disabled).");
            else if (source.Columns.Any(c => tgtCols.TryGetValue(c.Name, out var t) && (c.Identity != t.Identity || c.IdentitySeed != t.IdentitySeed || c.IdentityIncrement != t.IdentityIncrement)))
                reasons.Add("Column identity specification differs (table rebuild is disabled).");
            else if (source.Columns.Any(c => tgtCols.TryGetValue(c.Name, out var t) && !string.Equals(c.Generated ?? "", t.Generated ?? "", StringComparison.OrdinalIgnoreCase)))
                reasons.Add("Computed column expression differs; review table definitions.");
            else if (!source.Unsupported.SequenceEqual(target.Unsupported, StringComparer.Ordinal))
            {
                foreach (var u in source.Unsupported.Except(target.Unsupported, StringComparer.Ordinal))
                    reasons.Add($"Source-only unsupported property: {u} (review manually).");
                foreach (var u in target.Unsupported.Except(source.Unsupported, StringComparer.Ordinal))
                    reasons.Add($"Target-only unsupported property: {u} (review manually).");
                if (reasons.Count == 0)
                    reasons.Add("Unsupported table properties differ; review table definitions.");
            }
            else
                reasons.Add("Table metadata differs (primary key, constraints, or collation); review table definitions.");
        }
        return string.Join("\n", statements);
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