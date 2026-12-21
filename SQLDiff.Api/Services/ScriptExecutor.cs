using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services
{
    public static class ScriptExecutor
    {
        public static ExecuteSyncResult Execute(ConnectionConfig target, string script)
        {
            var result = new ExecuteSyncResult();
            var stopwatch = Stopwatch.StartNew();

            if (string.IsNullOrWhiteSpace(script))
            {
                result.Success = false;
                result.Message = "The execution script is empty.";
                return result;
            }

            // Split script into batches delimited by GO (case-insensitive on separate line)
            var batches = SplitIntoBatches(script);
            if (batches.Count == 0)
            {
                result.Success = false;
                result.Message = "No valid T-SQL statements found in script.";
                return result;
            }

            string connectionString = target.ToConnectionString();

            try
            {
                using var conn = new SqlConnection(connectionString);

                conn.InfoMessage += (sender, args) =>
                {
                    foreach (SqlError err in args.Errors)
                    {
                        var prefix = err.Class > 10 ? "[ERROR]" : "[INFO]";
                        result.Logs.Add($"{prefix} (Line {err.LineNumber}): {err.Message}");
                    }
                };

                conn.Open();
                result.Logs.Add($"Connected to server '{target.Server}', database '{target.Database}'.");
                result.Logs.Add($"Preparing to execute {batches.Count} batch(es)...");

                int batchIndex = 0;
                foreach (var batch in batches)
                {
                    batchIndex++;
                    using var cmd = new SqlCommand(batch, conn);
                    cmd.CommandTimeout = 120; // 2 minutes per batch

                    try
                    {
                        int rows = cmd.ExecuteNonQuery();
                        result.BatchesExecuted++;
                        result.Logs.Add($"[BATCH {batchIndex}/{batches.Count}] Executed successfully.");
                    }
                    catch (SqlException ex)
                    {
                        result.Logs.Add($"[FAILED] Batch {batchIndex} failed: {ex.Message} (Error #{ex.Number}, Line {ex.LineNumber})");

                        // If transaction is still active, rollback safely
                        try
                        {
                            using var checkCmd = new SqlCommand("IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;", conn);
                            checkCmd.ExecuteNonQuery();
                            result.Logs.Add("[ROLLBACK] Transaction rolled back due to failure.");
                        }
                        catch (Exception rbEx)
                        {
                            result.Logs.Add($"[ROLLBACK WARNING] Failed to rollback transaction: {rbEx.Message}");
                        }

                        stopwatch.Stop();
                        result.Success = false;
                        result.ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
                        result.Message = $"Batch {batchIndex} failed: {ex.Message}";
                        return result;
                    }
                }

                stopwatch.Stop();
                result.Success = true;
                result.ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
                result.Message = $"Successfully executed all {result.BatchesExecuted} batch(es) in {result.ElapsedMilliseconds:N0}ms.";
                result.Logs.Add($"[COMPLETE] Migration applied successfully in {result.ElapsedMilliseconds:N0}ms.");
                return result;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                result.Success = false;
                result.ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
                result.Message = $"Connection or execution failed: {ex.Message}";
                result.Logs.Add($"[FATAL ERROR] {ex.Message}");
                return result;
            }
        }

        private static List<string> SplitIntoBatches(string script)
        {
            return SqlBatchParser.Parse(script).ToList();
        }
    }
}
