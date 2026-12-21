using System.Text.Json;
using SQLDiff.Api.Models;
using SQLDiff.Api.Providers;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Migrations;

public sealed class MigrationService(ProviderRegistry providers, MigrationJournal journal, AuditStore audit)
{
    public async Task<MigrationAssessment> AssessAsync(MigrationRequest request, CancellationToken token)
    {
        if (request.Mode is not ("Offline" or "LowDowntime")) throw new InvalidOperationException("Choose Offline or LowDowntime explicitly.");
        if (!((request.Source.Provider == ProviderIds.SqlServer && request.Target.Provider == ProviderIds.MySql) || (request.Source.Provider == ProviderIds.MySql && request.Target.Provider == ProviderIds.SqlServer)))
            throw new InvalidOperationException("The first cross-engine migration pair is SQL Server and MySQL, in either direction.");
        var source = await providers.DiscoverAsync(request.Source, token); var target = await providers.DiscoverAsync(request.Target, token);
        var result = BuildAssessment(request, source, target, providers.Get(target.Provider));
        await using var c = providers.Get(source.Provider).CreateConnection(providers.Resolve(request.Source)); await c.OpenAsync(token);
        if (source.Provider == ProviderIds.SqlServer)
        {
            var rows = await c.RowsAsync("SELECT COALESCE(SUM(reserved_page_count)*8192,0) AS bytes FROM sys.dm_db_partition_stats", token);
            result.EstimatedBytes = Convert.ToInt64(rows[0].GetValueOrDefault("bytes") ?? 0);
            var capture = await c.RowsAsync("SELECT is_cdc_enabled AS enabled FROM sys.databases WHERE database_id=DB_ID()", token);
            result.CaptureInstructions.Add("A DBA must review edition support, SQL Server Agent availability, CDC table capture instances, permissions and retention. SQLDiff does not enable CDC automatically.");
            if (!capture[0].B("enabled")) result.Issues.Add(new(request.Mode == "LowDowntime" ? "Blocker" : "Info", "Capture", "SQL Server CDC is not enabled for this database."));
        }
        else
        {
            var size = await c.RowsAsync("SELECT COALESCE(SUM(DATA_LENGTH+INDEX_LENGTH),0) AS bytes FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE()", token); result.EstimatedBytes = Convert.ToInt64(size[0].GetValueOrDefault("bytes") ?? 0);
            var rows = await c.RowsAsync("SELECT @@log_bin AS enabled,@@binlog_format AS format,@@binlog_row_image AS image,@@gtid_mode AS gtid", token);
            result.CaptureInstructions.Add("A DBA must review ROW binary logging, FULL row images, GTID consistency, replication privileges and retention. SQLDiff does not change these server settings automatically.");
            if (!rows[0].B("enabled") || rows[0].S("format") != "ROW" || rows[0].S("image") != "FULL" || rows[0].S("gtid") != "ON") result.Issues.Add(new(request.Mode == "LowDowntime" ? "Blocker" : "Info", "Capture", "ROW/FULL binary logging and GTID mode are required for the planned low-downtime adapter."));
        }
        if (request.Mode == "LowDowntime") result.Issues.Add(new("Blocker", "Qualification", "Low-downtime execution is disabled until snapshot boundaries, change replay, retention recovery and MySQL 8.4 binlog compatibility pass qualification. Choose Offline explicitly if acceptable."));
        return result;
    }
    public static MigrationAssessment BuildAssessment(MigrationRequest request, DbCatalog source, DbCatalog target, IDatabaseProvider targetProvider)
    {
        var result = new MigrationAssessment { SourceFingerprint = source.Fingerprint, TargetFingerprint = target.Fingerprint, ManualObjects = source.CodeObjects };
        void Block(string obj, string message) => result.Issues.Add(new("Blocker", obj, message));
        if (target.Tables.Count != 0 || target.CodeObjects.Count != 0) Block("Target", "A dedicated empty target database is required, including no views, routines or triggers.");
        if (source.Tables.Count == 0) Block("Source", "No source tables were discovered.");
        foreach (var issue in source.Unsupported.Concat(target.Unsupported)) Block("Catalog", issue);
        if (source.CodeObjects.Count > 0 && !request.AcceptManualCodeConversion) Block("Database code", "Acknowledge manual conversion of views, routines and triggers before approving.");
        if (request.Mappings.Count != source.Tables.Count || request.Mappings.Select(m => (m.SourceSchema, m.SourceTable)).Distinct().Count() != request.Mappings.Count) Block("Mapping", "Provide exactly one explicit mapping for every source table.");
        if (request.Mappings.Select(m => m.TargetSchema + "." + m.TargetTable).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Mappings.Count) Block("Mapping", "Target table names collide under case-insensitive comparison.");
        foreach (var table in source.Tables)
        {
            var mapping = request.Mappings.SingleOrDefault(m => m.SourceSchema == table.Schema && m.SourceTable == table.Name);
            if (mapping == null) { Block(table.Key, "An explicit target mapping is required."); continue; }
            if (mapping.TargetTable.StartsWith("_sqldiff", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(mapping.TargetTable) || string.IsNullOrWhiteSpace(mapping.TargetSchema)) { Block(table.Key, "Target identifier is empty or reserved."); continue; }
            if (mapping.TargetTable.Length > (target.Provider == ProviderIds.MySql ? 64 : 128) || mapping.TargetSchema.Length > (target.Provider == ProviderIds.MySql ? 64 : 128)) Block(table.Key, "Target identifier exceeds provider limits.");
            if (target.Provider == ProviderIds.MySql && mapping.TargetSchema != request.Target.Database) Block(table.Key, "MySQL target schema must be the approved target database.");
            if (target.Provider == ProviderIds.MySql && mapping.TargetTable != mapping.TargetTable.ToLowerInvariant()) Block(table.Key, "Use lowercase target table names for portable MySQL identifier behavior.");
            if (table.Unsupported.Count > 0) foreach (var reason in table.Unsupported) Block(table.Key, reason);
            if (table.PrimaryKey.Count == 0) Block(table.Key, "A stable primary key is required for resumable copying and verification.");
            if (table.Constraints.Count > 0) Block(table.Key, "Check constraints require manual expression conversion.");
            var mapped = new MappedTable { Mapping = mapping, PrimaryKey = table.PrimaryKey };
            foreach (var column in table.Columns)
            {
                try
                {
                    string type = TypeMapping.Map(column, source.Provider, target.Provider);
                    if (column.Identity && source.Provider == ProviderIds.SqlServer && (column.IdentitySeed != "1" || column.IdentityIncrement != "1" || column.DataType is not ("bigint" or "int" or "smallint" or "tinyint"))) throw new InvalidOperationException("Only SQL Server integer identity columns with seed 1 and increment 1 have a qualified MySQL mapping.");
                    if (column.Name.Length > (target.Provider == ProviderIds.MySql ? 64 : 128)) throw new InvalidOperationException("Column name exceeds target limits.");
                    if (column.Name.Contains(',')) throw new InvalidOperationException("Comma-containing identifiers require explicit index metadata handling.");
                    if (table.PrimaryKey.Contains(column.Name) && (type.Contains("max") || type.Contains("text") || type.Contains("blob") || column.DataType.Contains("char", StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Text/binary or collation-sensitive primary keys require explicit reviewed key conversion.");
                    mapped.Columns.Add(new(column.Name, column.Name, type, column.Nullable, column.Identity, TypeMapping.DefaultSql(column)));
                }
                catch (InvalidOperationException ex) { Block(table.Key + "." + column.Name, ex.Message); }
            }
            if (mapped.Columns.Count != table.Columns.Count) continue;
            string Q(string name) => targetProvider.Quote(name);
            string tableName = Q(mapping.TargetSchema) + "." + Q(mapping.TargetTable);
            var parts = mapped.Columns.Select(c => Q(c.Target) + " " + c.TargetType + (c.Identity ? target.Provider == ProviderIds.SqlServer ? " IDENTITY(1,1)" : " AUTO_INCREMENT" : "") + (c.Nullable ? " NULL" : " NOT NULL") + (c.DefaultSql == null ? "" : " DEFAULT " + c.DefaultSql)).ToList();
            foreach (var column in table.Columns)
                if (TypeMapping.RangeCheck(column, source.Provider, Q(column.Name)) is { } check) parts.Add("CHECK (" + check + ")");
            if (mapped.PrimaryKey.Count > 0) parts.Add("PRIMARY KEY (" + string.Join(",", mapped.PrimaryKey.Select(Q)) + ")");
            if (mapped.Columns.Count(c => c.Identity) > 1 || mapped.Columns.Any(c => c.Identity && !mapped.PrimaryKey.Contains(c.Source))) Block(table.Key, "Identity columns must be a single primary-key column.");
            mapped.CreateSql = "CREATE TABLE " + tableName + " (\n" + string.Join(",\n", parts) + "\n)" + (target.Provider == ProviderIds.MySql ? " ENGINE=InnoDB" : "") + ";";
            foreach (var ix in table.Indexes)
            {
                var names = ix.Definition.Split(',');
                if (names.Any(n => !mapped.Columns.Any(c => c.Source == n))) { Block(table.Key, "Index metadata cannot be translated safely: " + ix.Name); continue; }
                if (ix.Unique && names.Any(n => table.Columns.Single(c => c.Name == n).Collation != null)) { Block(table.Key, "Unique text index requires explicit collation/uniqueness conversion: " + ix.Name); continue; }
                if (names.Any(n => mapped.Columns.Single(c => c.Source == n).TargetType.Contains("max") || mapped.Columns.Single(c => c.Source == n).TargetType.Contains("text") || mapped.Columns.Single(c => c.Source == n).TargetType.Contains("blob"))) { Block(table.Key, "Large-value index requires manual conversion: " + ix.Name); continue; }
                mapped.PostCopySql.Add("CREATE " + (ix.Unique ? "UNIQUE " : "") + "INDEX " + Q("ix_" + DacComparisonEngine.Hash(table.Key + ix.Name)[..24]) + " ON " + tableName + " (" + string.Join(",", names.Select(Q)) + ");");
            }
            foreach (var fk in table.ForeignKeys)
            {
                var referenced = request.Mappings.SingleOrDefault(m => m.SourceSchema == fk.ReferencedSchema && m.SourceTable == fk.ReferencedTable);
                if (referenced == null || fk.UpdateRule is not ("NO ACTION" or "RESTRICT") || fk.DeleteRule is not ("NO ACTION" or "RESTRICT")) { Block(table.Key, "Foreign-key actions or external references require manual conversion: " + fk.Name); continue; }
                mapped.PostCopySql.Add("ALTER TABLE " + tableName + " ADD CONSTRAINT " + Q("fk_" + DacComparisonEngine.Hash(table.Key + fk.Name)[..24]) + " FOREIGN KEY (" + string.Join(",", fk.Columns.Select(Q)) + ") REFERENCES " + Q(referenced.TargetSchema) + "." + Q(referenced.TargetTable) + " (" + string.Join(",", fk.ReferencedColumns.Select(Q)) + ");");
            }
            result.Tables.Add(mapped);
        }
        return result;
    }
    public async Task<MigrationPlanSummary> CreatePlanAsync(MigrationRequest input, CancellationToken token)
    {
        var request = JsonSerializer.Deserialize<MigrationRequest>(JsonSerializer.Serialize(input))!;
        request.Source = providers.Resolve(request.Source); request.Target = providers.Resolve(request.Target);
        var assessment = await AssessAsync(request, token);
        if (!assessment.CanApprove) throw new InvalidOperationException("Migration assessment contains blockers. Resolve every blocker before creating an executable plan.");
        var plan = new MigrationPlan { Request = request, Assessment = assessment }; plan.Hash = PlanHash(plan); journal.SavePlan(plan);
        audit.Append(Event(plan, "MigrationPlanCreated", "Pending")); return new(plan.Id, plan.Hash, plan.Expires, assessment);
    }
    public static string PlanHash(MigrationPlan plan)
    {
        var copy = JsonSerializer.Deserialize<MigrationPlan>(JsonSerializer.Serialize(plan))!; copy.Hash = ""; copy.Request.Source.Password = ""; copy.Request.Target.Password = "";
        return DacComparisonEngine.Hash(JsonSerializer.Serialize(copy));
    }
    public async Task<MigrationJob> ApproveAsync(string id, MigrationApproval approval, CancellationToken token)
    {
        var plan = journal.LoadPlan(id); CheckApproval(plan, approval);
        if (plan.Expires <= DateTimeOffset.UtcNow) throw new InvalidOperationException("Migration plan expired. Assess again.");
        audit.EnsureReadyForTarget(ProviderRegistry.Identity(plan.Request.Target), plan.Request.Target.Database);
        if (plan.Request.Target.Provider == ProviderIds.SqlServer) audit.EnsureReadyForTarget(plan.Request.Target.Server, plan.Request.Target.Database);
        var fresh = await AssessAsync(plan.Request, token);
        if (!fresh.CanApprove || fresh.SourceFingerprint != plan.Assessment.SourceFingerprint || fresh.TargetFingerprint != plan.Assessment.TargetFingerprint) throw new InvalidOperationException("Schema drift or migration prerequisites changed. Assess again.");
        var job = journal.Approve(plan); audit.Append(Event(plan, "MigrationApproved", "Pending")); return job;
    }
    public static void CheckApproval(MigrationPlan p, MigrationApproval a)
    {
        if (p.Hash != a.PlanHash || !a.AcknowledgeRisk || !a.TargetExclusive || a.TargetDatabaseConfirmation != p.Request.Target.Database || (p.Request.Mode == "Offline" && !a.SourceWritesPaused)) throw new InvalidOperationException("Confirm the plan hash, exact target, exclusive target access and required source write pause.");
    }
    public MigrationJob Action(string id, string action, MigrationApproval? approval = null)
    {
        var plan = journal.PlanForJob(id);
        if (action is "Resume" or "Cutover") { if (approval == null) throw new InvalidOperationException("Reconfirmation is required."); CheckApproval(plan, approval); }
        if (action == "Resume")
        {
            var last = audit.Read().LastOrDefault(r => r.Event.PlanId == plan.Id);
            if (last?.Event.Outcome is "FailedReviewRequired" or "CancelledReviewRequired") throw new InvalidOperationException("Review the interrupted migration's database state and acknowledge its audit entry with a review note before resuming.");
        }
        return journal.Update(id, job => action switch
        {
            "Pause" when job.State == "Approved" => job with { State = "Paused", RequestedAction = "Pause", Message = "Paused before worker startup." },
            "Pause" when MigrationStates.Active.Contains(job.State) => job with { RequestedAction = "Pause", Message = "Pause requested; current transaction will finish safely." },
            "Resume" when MigrationStates.Resumable.Contains(job.State) => job with { State = "Approved", RequestedAction = "Run", Message = "Resume explicitly approved." },
            "Abort" when job.State is not ("Completed" or "Aborted") => job with { RequestedAction = "Abort", Message = "Abort requested; target is retained for inspection." },
            _ => throw new InvalidOperationException("This action is not valid for the current job state.")
        });
    }
    public static AuditEvent Event(MigrationPlan p, string action, string outcome) => new(p.Id, action, p.Request.Target.Provider == ProviderIds.SqlServer ? p.Request.Target.Server : ProviderRegistry.Identity(p.Request.Target), p.Request.Target.Database, p.Hash, p.Assessment.Tables.Select(t => t.Mapping.SourceSchema + "." + t.Mapping.SourceTable).ToArray(), false, outcome);
}
