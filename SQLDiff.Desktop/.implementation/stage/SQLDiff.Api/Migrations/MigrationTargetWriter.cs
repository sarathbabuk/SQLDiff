using System.Data.Common;
using SQLDiff.Api.Providers;

namespace SQLDiff.Api.Migrations;

public interface IMigrationTargetWriter
{
    Task CopyBatchAsync(DbConnection target, string targetName, MappedTable table, string controlName, string jobId, string tableId,
        IReadOnlyList<object?[]> batch, long rows, string digest, CancellationToken token);
}

/// <summary>Data and checkpoint commit together. A failed row or stale checkpoint rolls back the complete batch.</summary>
public sealed class MigrationTargetWriter(IDatabaseProvider provider) : IMigrationTargetWriter
{
    public async Task CopyBatchAsync(DbConnection target, string targetName, MappedTable table, string controlName, string jobId, string tableId,
        IReadOnlyList<object?[]> batch, long rows, string digest, CancellationToken token)
    {
        if (batch.Count == 0 || table.Columns.Count == 0 || batch.Any(r => r.Length != table.Columns.Count) || rows < batch.Count) throw new InvalidOperationException("Invalid copy batch shape.");
        await using var tx = await target.BeginTransactionAsync(token);
        int rowsPerStatement = Math.Max(1, Math.Min(128, 2000 / table.Columns.Count));
        foreach (var chunk in batch.Chunk(rowsPerStatement))
        {
            var values = new List<(string, object?)>(); var tuples = new List<string>();
            foreach (var row in chunk)
            {
                var names = new List<string>();
                foreach (var raw in row)
                {
                    string parameter = "@p" + values.Count; names.Add(parameter);
                    object? value = provider.Id != ProviderIds.SqlServer ? raw : raw switch { ulong n => (decimal)n, uint n => (long)n, ushort n => (int)n, sbyte n => (short)n, _ => raw };
                    values.Add((parameter, value));
                }
                tuples.Add("(" + string.Join(",", names) + ")");
            }
            string sql = "INSERT INTO " + targetName + " (" + string.Join(",", table.Columns.Select(c => provider.Quote(c.Target))) + ") VALUES " + string.Join(",", tuples);
            await using var command = target.Command(sql, tx, values.ToArray()); await command.ExecuteNonQueryAsync(token);
        }
        await using var checkpoint = target.Command("UPDATE " + controlName + " SET rows_done=@rows,digest=@digest WHERE job_id=@job AND table_id=@table AND rows_done=@previous AND complete=0", tx,
            ("@rows", rows), ("@digest", digest), ("@job", jobId), ("@table", tableId), ("@previous", rows - batch.Count));
        if (await checkpoint.ExecuteNonQueryAsync(token) != 1) throw new InvalidOperationException("Checkpoint ownership or copy position changed.");
        await tx.CommitAsync(token);
    }
}
