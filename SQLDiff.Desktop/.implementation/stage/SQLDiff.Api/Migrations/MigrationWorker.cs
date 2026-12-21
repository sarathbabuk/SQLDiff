using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using SQLDiff.Api.Providers;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Migrations;

/// <summary>Offline copy with target-transaction checkpoints, deterministic validation and explicit cutover.</summary>
public sealed class MigrationWorker(ProviderRegistry providers, MigrationJournal journal, AuditStore audit, Action<long>? batchCommitted = null)
{
    private const string ControlTable = "_sqldiff_migration";
    private const int BatchRows = 128;
    private const long MaxValueBytes = 16 * 1024 * 1024;
    private sealed record Checkpoint(long Rows, string Digest, bool Complete);
    public async Task<int> RunAsync(string jobId, CancellationToken token)
    {
        await using var lease = journal.Lease(jobId);
        var job = journal.Job(jobId); var plan = journal.PlanForJob(jobId);
        if (job.PlanHash != plan.Hash || job.State is not ("Approved" or "Starting")) throw new InvalidOperationException("Job must be explicitly approved or resumed before worker startup.");
        if (plan.Request.Mode != "Offline") throw new InvalidOperationException("Change-capture execution has not passed qualification.");
        var sourceProvider = providers.Get(plan.Request.Source.Provider); var targetProvider = providers.Get(plan.Request.Target.Provider);
        await using var source = sourceProvider.CreateConnection(providers.Resolve(plan.Request.Source));
        await using var target = targetProvider.CreateConnection(providers.Resolve(plan.Request.Target));
        bool locked = false;
        try
        {
            // Verify the audit chain before any target DDL. Own paused/resumable work keeps its reservation.
            var reservation = MigrationService.Event(plan, "", "");
            var prior = audit.Read().Where(r => r.Event.TargetServer == reservation.TargetServer && r.Event.TargetDatabase == reservation.TargetDatabase && r.Event.PlanId != plan.Id)
                .GroupBy(r => r.Event.PlanId).Select(g => g.Last()).FirstOrDefault(r => AuditStore.NeedsReview(r.Event.Outcome));
            if (prior != null) throw new InvalidOperationException("Another operation requires target review.");
            await source.OpenAsync(token); await target.OpenAsync(token);
            if (targetProvider.Id == ProviderIds.MySql)
            {
                var settings = await target.RowsAsync("SELECT @@sql_mode AS mode,@@auto_increment_increment AS increment_value,@@auto_increment_offset AS offset_value", token);
                if (!settings[0].S("mode").Split(',').Any(v => v is "STRICT_ALL_TABLES" or "STRICT_TRANS_TABLES") || settings[0].N("increment_value") != 1 || settings[0].N("offset_value") != 1)
                    throw new InvalidOperationException("Target requires strict SQL mode and standard identity settings.");
            }
            if (sourceProvider.Id == ProviderIds.MySql)
            {
                var settings = await source.RowsAsync("SELECT @@auto_increment_increment AS increment_value,@@auto_increment_offset AS offset_value", token);
                if (settings[0].N("increment_value") != 1 || settings[0].N("offset_value") != 1) throw new InvalidOperationException("Nonstandard MySQL identity settings require manual conversion.");
            }
            await LockTargetAsync(target, targetProvider, token); locked = true;
            var catalog = await providers.DiscoverAsync(plan.Request.Source, token);
            if (catalog.Fingerprint != plan.Assessment.SourceFingerprint) throw new InvalidOperationException("Source schema drift.");
            var beforeTarget = await providers.DiscoverAsync(plan.Request.Target, token);
            if (job.TargetFingerprint != null && beforeTarget.Fingerprint != job.TargetFingerprint) throw new InvalidOperationException("Target schema changed since the last durable worker state.");
            if (job.TargetFingerprint == null && beforeTarget.Tables.Any(t => t.Name == ControlTable)) throw new InvalidOperationException("Target initialization was interrupted before its schema was anchored. Use a fresh empty target.");
            audit.Append(MigrationService.Event(plan, "MigrationStarted", "Running"));
            await EnsureTargetAsync(plan, target, targetProvider, token);
            var initialized = await providers.DiscoverAsync(plan.Request.Target, token);
            journal.Update(jobId, j => j with { TargetFingerprint = initialized.Fingerprint });
            journal.Update(jobId, j => j with { State = "Copying", Message = "Copying with source writes paused; target remains reserved." });
            var watch = Stopwatch.StartNew(); long total = 0;
            foreach (var table in plan.Assessment.Tables)
            {
                if (StopRequested(jobId, plan)) return 0;
                string sourceName = sourceProvider.Quote(table.Mapping.SourceSchema) + "." + sourceProvider.Quote(table.Mapping.SourceTable);
                string targetName = targetProvider.Quote(table.Mapping.TargetSchema) + "." + targetProvider.Quote(table.Mapping.TargetTable);
                string tableId = TableId(table);
                var checkpoint = await GetCheckpointAsync(target, targetProvider, plan.Id, tableId, token);
                // Before replaying a partially copied table, verify its committed prefix against both databases.
                var committedTarget = await DigestAsync(target, targetProvider, targetName, table, checkpoint.Rows, token);
                if (committedTarget.Rows != checkpoint.Rows || committedTarget.Digest != checkpoint.Digest) throw new InvalidOperationException("Target data differs from its committed checkpoint.");
                await using var command = source.Command("SELECT " + string.Join(",", table.Columns.Select(c => sourceProvider.Quote(c.Source))) + " FROM " + sourceName + " ORDER BY " + string.Join(",", table.PrimaryKey.Select(sourceProvider.Quote)));
                await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token);
                long rows = 0; string digest = ""; var batch = new List<object?[]>(); long batchBytes = 0;
                if (table.Columns.Any(c => c.Identity) && targetProvider.Id == ProviderIds.SqlServer) await ExecuteAsync(target, "SET IDENTITY_INSERT " + targetName + " ON", null, token);
                try
                {
                    while (await reader.ReadAsync(token))
                    {
                        var values = ReadValues(reader); rows++; digest = CanonicalValues.RowDigest(digest, values, table.Columns);
                        if (rows <= checkpoint.Rows)
                        {
                            if (rows == checkpoint.Rows && digest != checkpoint.Digest) throw new InvalidOperationException("Source prefix changed while offline writes were expected to be paused.");
                            continue;
                        }
                        if (checkpoint.Complete) throw new InvalidOperationException("Source rows changed after the table completed.");
                        batch.Add(values); batchBytes += values.Sum(v => v is byte[] b ? b.LongLength : v is string s ? s.Length * 2L : 16L);
                        if (batch.Count < BatchRows && batchBytes < 8 * 1024 * 1024) continue;
                        await CommitBatchAsync(target, targetProvider, targetName, table, plan.Id, tableId, batch, rows, digest, token);
                        batch.Clear(); batchBytes = 0;
                        journal.Update(jobId, j => j with { RowsCopied = total + rows, CurrentTable = sourceName, RowsPerSecond = (total + rows) / Math.Max(1, watch.Elapsed.TotalSeconds) });
                        batchCommitted?.Invoke(total + rows);
                        if (StopRequested(jobId, plan)) return 0;
                    }
                    if (rows < checkpoint.Rows || (checkpoint.Rows > 0 && rows == checkpoint.Rows && digest != checkpoint.Digest)) throw new InvalidOperationException("Source row count or prefix no longer matches the checkpoint.");
                    if (batch.Count > 0) await CommitBatchAsync(target, targetProvider, targetName, table, plan.Id, tableId, batch, rows, digest, token);
                    await SetCompleteAsync(target, targetProvider, plan.Id, tableId, rows, digest, token);
                    total += rows;
                }
                finally
                {
                    if (table.Columns.Any(c => c.Identity) && targetProvider.Id == ProviderIds.SqlServer) await ExecuteAsync(target, "SET IDENTITY_INSERT " + targetName + " OFF", null, CancellationToken.None);
                }
            }
            journal.Update(jobId, j => j with { State = "Validating", RowsCopied = total, CurrentTable = null, Message = "Comparing canonical source and target data and applying constraints." });
            if ((await providers.DiscoverAsync(plan.Request.Target, token)).Fingerprint != journal.Job(jobId).TargetFingerprint) throw new InvalidOperationException("Target schema drift during copy.");
            await VerifyAsync(plan, source, target, sourceProvider, targetProvider, token);
            await ApplyConstraintsAsync(jobId, plan, source, target, targetProvider, token);
            await VerifyAsync(plan, source, target, sourceProvider, targetProvider, token);
            if (StopRequested(jobId, plan)) return 0;
            journal.Update(jobId, j => j with { State = "AwaitingCutover", Message = "Copy and validation passed. Keep source writes paused and target reserved; explicitly approve cutover.", RecoveryInstructions = "Cutover revalidates both databases. Retain the source and switch application connections only after completion." });
            audit.Append(MigrationService.Event(plan, "MigrationValidated", "Running")); return 0;
        }
        catch (OperationCanceledException)
        {
            journal.Update(jobId, j => j with { State = "Interrupted", RequestedAction = "Pause", Message = "Worker stopped. Current transaction rolled back; review and explicitly resume with source writes paused." });
            audit.Append(MigrationService.Event(plan, "MigrationInterrupted", "CancelledReviewRequired")); return 2;
        }
        catch
        {
            // Never persist database exception text: it may contain values or credentials.
            journal.Update(jobId, j => j with { State = "Interrupted", RequestedAction = "Pause", Message = "Migration stopped by a database, drift, integrity or conversion failure. Inspect source/target and worker exit status before explicitly resuming.", RecoveryInstructions = "Do not release the target to applications. Resume rechecks committed prefixes. If schema or source data changed, retain evidence and create a fresh migration into a new empty target." });
            audit.Append(MigrationService.Event(plan, "MigrationInterrupted", "FailedReviewRequired")); return 1;
        }
        finally { if (locked) await UnlockTargetAsync(target, targetProvider); }
    }
    private bool StopRequested(string id, MigrationPlan plan)
    {
        string requested = journal.Job(id).RequestedAction;
        if (requested is not ("Pause" or "Abort")) return false;
        journal.Update(id, j => j with { State = requested == "Abort" ? "Aborted" : "Paused", Message = "Stopped at a committed batch boundary. Source and target must remain reserved." });
        audit.Append(MigrationService.Event(plan, "Migration" + requested, requested == "Abort" ? "CancelledReviewRequired" : "Running")); return true;
    }
    public async Task<MigrationJob> CutoverAsync(string id, MigrationApproval approval, CancellationToken token)
    {
        await using var lease = journal.Lease(id); var plan = journal.PlanForJob(id); MigrationService.CheckApproval(plan, approval);
        if (journal.Job(id).State != "AwaitingCutover") throw new InvalidOperationException("Job has not passed copy and validation.");
        var sp = providers.Get(plan.Request.Source.Provider); var tp = providers.Get(plan.Request.Target.Provider);
        await using var source = sp.CreateConnection(providers.Resolve(plan.Request.Source)); await source.OpenAsync(token);
        await using var target = tp.CreateConnection(providers.Resolve(plan.Request.Target)); await target.OpenAsync(token);
        await LockTargetAsync(target, tp, token);
        try
        {
            if ((await providers.DiscoverAsync(plan.Request.Target, token)).Fingerprint != journal.Job(id).TargetFingerprint) throw new InvalidOperationException("Target schema changed before cutover.");
            await VerifyAsync(plan, source, target, sp, tp, token);
            audit.Append(MigrationService.Event(plan, "MigrationCutoverApproved", "Succeeded"));
            return journal.Update(id, j => j with { State = "Completed", RequestedAction = "None", Message = "Cutover validation passed. Switch application connections manually; retain the source for recovery." });
        }
        finally { await UnlockTargetAsync(target, tp); }
    }
    private async Task EnsureTargetAsync(MigrationPlan plan, DbConnection target, IDatabaseProvider provider, CancellationToken token)
    {
        var catalog = await providers.DiscoverAsync(plan.Request.Target, token);
        bool existingControl = catalog.Tables.Any(t => t.Name == ControlTable && t.Schema == ControlSchema(plan, provider));
        string control = ControlName(plan, provider);
        if (!existingControl)
        {
            if (catalog.Fingerprint != plan.Assessment.TargetFingerprint) throw new InvalidOperationException("Target schema drift before initialization.");
            if (provider.Id == ProviderIds.SqlServer)
                foreach (var schema in plan.Assessment.Tables.Select(t => t.Mapping.TargetSchema).Distinct()) await ExecuteAsync(target, "IF SCHEMA_ID(@schema) IS NULL EXEC('CREATE SCHEMA ' + QUOTENAME(@schema))", null, token, ("@schema", schema));
            await ExecuteAsync(target, "CREATE TABLE " + control + " (job_id varchar(64) NOT NULL,table_id varchar(64) NOT NULL,rows_done bigint NOT NULL,digest varchar(64) NOT NULL,complete int NOT NULL,PRIMARY KEY(job_id,table_id))" + (provider.Id == ProviderIds.MySql ? " ENGINE=InnoDB" : ""), null, token);
        }
        var other = await target.RowsAsync("SELECT DISTINCT job_id FROM " + control + " WHERE job_id<>@job", token, null, ("@job", plan.Id));
        if (other.Count != 0) throw new InvalidOperationException("Target is reserved by another migration.");
        var expectedKeys = plan.Assessment.Tables.Select(t => t.Mapping.TargetSchema + "." + t.Mapping.TargetTable).Append(ControlSchema(plan, provider) + "." + ControlTable).ToHashSet(StringComparer.Ordinal);
        if (catalog.CodeObjects.Count > 0 || catalog.Tables.Any(t => !expectedKeys.Contains(t.Key))) throw new InvalidOperationException("Unexpected target objects were created.");
        foreach (var table in plan.Assessment.Tables)
        {
            string tid = TableId(table);
            var found = await target.RowsAsync("SELECT rows_done FROM " + control + " WHERE job_id=@job AND table_id=@table", token, null, ("@job", plan.Id), ("@table", tid));
            var actual = catalog.Tables.SingleOrDefault(t => t.Schema == table.Mapping.TargetSchema && t.Name == table.Mapping.TargetTable);
            if (found.Count == 0)
            {
                if (actual != null) throw new InvalidOperationException("Uncheckpointed target table requires inspection; use a fresh empty target if initialization was interrupted.");
                await ExecuteAsync(target, table.CreateSql, null, token);
                await ExecuteAsync(target, "INSERT INTO " + control + "(job_id,table_id,rows_done,digest,complete) VALUES(@job,@table,0,'',0)", null, token, ("@job", plan.Id), ("@table", tid));
            }
            else
            {
                if (actual == null || actual.Columns.Count != table.Columns.Count || !actual.PrimaryKey.SequenceEqual(table.PrimaryKey)) throw new InvalidOperationException("Target table schema no longer matches the approved plan.");
                for (int i = 0; i < actual.Columns.Count; i++) if (actual.Columns[i].Name != table.Columns[i].Target || actual.Columns[i].Nullable != table.Columns[i].Nullable) throw new InvalidOperationException("Target column schema drift.");
            }
        }
    }
    private static string ControlSchema(MigrationPlan plan, IDatabaseProvider provider) => provider.Id == ProviderIds.SqlServer ? "dbo" : plan.Request.Target.Database;
    private static string ControlName(MigrationPlan plan, IDatabaseProvider provider) => provider.Quote(ControlSchema(plan, provider)) + "." + provider.Quote(ControlTable);
    private static string TableId(MappedTable table) => DacComparisonEngine.Hash(table.Mapping.SourceSchema + "." + table.Mapping.SourceTable);
    private static string ControlForConnection(DbConnection connection, IDatabaseProvider p) => p.Quote(p.Id == ProviderIds.SqlServer ? "dbo" : connection.Database) + "." + p.Quote(ControlTable);
    private static async Task<Checkpoint> GetCheckpointAsync(DbConnection connection, IDatabaseProvider p, string job, string table, CancellationToken token)
    {
        var rows = await connection.RowsAsync("SELECT rows_done,digest,complete FROM " + ControlForConnection(connection, p) + " WHERE job_id=@job AND table_id=@table", token, null, ("@job", job), ("@table", table));
        if (rows.Count != 1) throw new InvalidOperationException("Target checkpoint missing."); return new(Convert.ToInt64(rows[0]["rows_done"]), rows[0].S("digest"), rows[0].B("complete"));
    }
    private static async Task CommitBatchAsync(DbConnection target, IDatabaseProvider p, string name, MappedTable table, string job, string tableId, List<object?[]> batch, long rows, string digest, CancellationToken token)
    {
        await new MigrationTargetWriter(p).CopyBatchAsync(target, name, table, ControlForConnection(target, p), job, tableId, batch, rows, digest, token);
    }
    private static async Task SetCompleteAsync(DbConnection target, IDatabaseProvider p, string job, string table, long rows, string digest, CancellationToken token) => await ExecuteAsync(target, "UPDATE " + ControlForConnection(target, p) + " SET complete=1 WHERE job_id=@job AND table_id=@table AND rows_done=@rows AND digest=@digest", null, token, ("@job", job), ("@table", table), ("@rows", rows), ("@digest", digest));
    private static object?[] ReadValues(DbDataReader reader)
    {
        var values = new object?[reader.FieldCount];
        for (int i = 0; i < reader.FieldCount; i++)
        {
            if (reader.IsDBNull(i)) continue;
            object value;
            if (reader is Microsoft.Data.SqlClient.SqlDataReader sql && sql.GetDataTypeName(i) is "decimal" or "numeric")
            {
                var number = sql.GetSqlDecimal(i); System.Numerics.BigInteger integer = 0;
                foreach (int part in number.Data.Reverse()) integer = (integer << 32) + (uint)part;
                string digits = integer.ToString(CultureInfo.InvariantCulture).PadLeft(number.Scale + 1, '0');
                value = (number.IsPositive ? "" : "-") + (number.Scale > 0 ? digits.Insert(digits.Length - number.Scale, ".") : digits);
            }
            else if (reader is MySqlConnector.MySqlDataReader mysql && mysql.GetDataTypeName(i).Equals("DECIMAL", StringComparison.OrdinalIgnoreCase)) value = mysql.GetMySqlDecimal(i).ToString();
            else value = reader.GetValue(i);
            if (value is byte[] bytes && bytes.LongLength > MaxValueBytes || value is string text && text.Length * 2L > MaxValueBytes) throw new InvalidOperationException("A value exceeds this release's bounded migration value limit.");
            values[i] = value;
        }
        return values;
    }
    private sealed record DigestResult(long Rows, string Digest);
    private static async Task<DigestResult> DigestAsync(DbConnection connection, IDatabaseProvider p, string name, MappedTable table, long? limit, CancellationToken token)
    {
        await using var command = connection.Command("SELECT " + string.Join(",", table.Columns.Select(c => p.Quote(c.Target))) + " FROM " + name + " ORDER BY " + string.Join(",", table.PrimaryKey.Select(p.Quote)));
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token); long rows = 0; string digest = "";
        while ((!limit.HasValue || rows < limit.Value) && await reader.ReadAsync(token)) { digest = CanonicalValues.RowDigest(digest, ReadValues(reader), table.Columns); rows++; }
        if (limit.HasValue && await reader.ReadAsync(token)) throw new InvalidOperationException("Unexpected rows beyond target checkpoint.");
        return new(rows, digest);
    }
    private async Task VerifyAsync(MigrationPlan plan, DbConnection source, DbConnection target, IDatabaseProvider sp, IDatabaseProvider tp, CancellationToken token)
    {
        if ((await providers.DiscoverAsync(plan.Request.Source, token)).Fingerprint != plan.Assessment.SourceFingerprint) throw new InvalidOperationException("Source schema drift during migration.");
        foreach (var table in plan.Assessment.Tables)
        {
            string sourceName = sp.Quote(table.Mapping.SourceSchema) + "." + sp.Quote(table.Mapping.SourceTable), targetName = tp.Quote(table.Mapping.TargetSchema) + "." + tp.Quote(table.Mapping.TargetTable);
            var expected = await DigestAsync(source, sp, sourceName, table, null, token); var actual = await DigestAsync(target, tp, targetName, table, null, token);
            if (expected != actual) throw new InvalidOperationException("Source and target row counts or canonical checksums differ.");
            var cp = await GetCheckpointAsync(target, tp, plan.Id, TableId(table), token);
            if (!cp.Complete || cp.Rows != actual.Rows || cp.Digest != actual.Digest) throw new InvalidOperationException("Data differs from the durable copy checkpoint.");
        }
    }
    private async Task ApplyConstraintsAsync(string jobId, MigrationPlan plan, DbConnection source, DbConnection target, IDatabaseProvider provider, CancellationToken token)
    {
        foreach (var table in plan.Assessment.Tables)
        {
            string control = ControlName(plan, provider);
            foreach (var sql in table.PostCopySql)
            {
                string tid = DacComparisonEngine.Hash("ddl:" + sql);
                var row = await target.RowsAsync("SELECT complete FROM " + control + " WHERE job_id=@job AND table_id=@table", token, null, ("@job", plan.Id), ("@table", tid));
                if (row.Count != 0) { if (!row[0].B("complete")) throw new InvalidOperationException("Interrupted DDL requires review and a fresh target; it cannot be replayed blindly."); continue; }
                await ExecuteAsync(target, "INSERT INTO " + control + "(job_id,table_id,rows_done,digest,complete) VALUES(@job,@table,0,'',0)", null, token, ("@job", plan.Id), ("@table", tid));
                await ExecuteAsync(target, sql, null, token);
                var schema = await providers.DiscoverAsync(plan.Request.Target, token);
                journal.Update(jobId, j => j with { TargetFingerprint = schema.Fingerprint });
                await ExecuteAsync(target, "UPDATE " + control + " SET complete=1 WHERE job_id=@job AND table_id=@table", null, token, ("@job", plan.Id), ("@table", tid));
            }
            if (table.Columns.SingleOrDefault(c => c.Identity) is { } identity)
            {
                string name = provider.Quote(table.Mapping.TargetSchema) + "." + provider.Quote(table.Mapping.TargetTable);
                decimal counter;
                if (plan.Request.Source.Provider == ProviderIds.MySql)
                {
                    var rows = await source.RowsAsync("SELECT AUTO_INCREMENT AS counter FROM information_schema.TABLES WHERE TABLE_SCHEMA=@schema AND TABLE_NAME=@table", token, null, ("@schema", table.Mapping.SourceSchema), ("@table", table.Mapping.SourceTable));
                    counter = Convert.ToDecimal(rows.Single().GetValueOrDefault("counter") ?? 1m, CultureInfo.InvariantCulture) - 1m;
                }
                else
                {
                    var rows = await source.RowsAsync("SELECT CAST(last_value AS decimal(38,0)) AS counter FROM sys.identity_columns WHERE object_id=OBJECT_ID(@name)", token, null, ("@name", "[" + table.Mapping.SourceSchema.Replace("]", "]]") + "].[" + table.Mapping.SourceTable.Replace("]", "]]") + "]"));
                    counter = Convert.ToDecimal(rows.Single().GetValueOrDefault("counter") ?? 0m, CultureInfo.InvariantCulture);
                }
                if (counter < 0) throw new InvalidOperationException("Negative identity counters require manual conversion.");
                if (provider.Id == ProviderIds.SqlServer)
                {
                    await using var count = target.Command("SELECT COUNT_BIG(*) FROM " + name);
                    bool empty = Convert.ToInt64(await count.ExecuteScalarAsync(token), CultureInfo.InvariantCulture) == 0;
                    // DBCC requires a SQL string literal: escape it separately from quoted identifiers.
                    await ExecuteAsync(target, "DBCC CHECKIDENT ('" + name.Replace("'", "''") + "', RESEED, " + (empty ? counter + 1m : counter).ToString(CultureInfo.InvariantCulture) + ") WITH NO_INFOMSGS;", null, token);
                }
                else await ExecuteAsync(target, "ALTER TABLE " + name + " AUTO_INCREMENT=" + (counter + 1m).ToString(CultureInfo.InvariantCulture), null, token);
            }
        }
    }
    private static async Task ExecuteAsync(DbConnection c, string sql, DbTransaction? tx, CancellationToken token, params (string Name, object? Value)[] values) { await using var command = c.Command(sql, tx, values); await command.ExecuteNonQueryAsync(token); }
    private static async Task LockTargetAsync(DbConnection target, IDatabaseProvider p, CancellationToken token)
    {
        string sql = p.Id == ProviderIds.SqlServer ? "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'SQLDiff.Deployment',@LockMode=N'Exclusive',@LockOwner=N'Session',@LockTimeout=0; SELECT @r;" : "SELECT GET_LOCK(CONCAT('SQLDiff_',DATABASE()),0)";
        await using var command = target.Command(sql); int result = Convert.ToInt32(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
        if (p.Id == ProviderIds.SqlServer ? result < 0 : result != 1) throw new InvalidOperationException("Another operation owns this target.");
    }
    private static async Task UnlockTargetAsync(DbConnection c, IDatabaseProvider p)
    {
        try { await ExecuteAsync(c, p.Id == ProviderIds.SqlServer ? "EXEC sys.sp_releaseapplock @Resource=N'SQLDiff.Deployment',@LockOwner=N'Session'" : "SELECT RELEASE_LOCK(CONCAT('SQLDiff_',DATABASE()))", null, CancellationToken.None); } catch { }
    }
}
