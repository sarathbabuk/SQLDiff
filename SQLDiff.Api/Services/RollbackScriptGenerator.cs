using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services
{
    public static class RollbackScriptGenerator
    {
        public static RollbackResult Generate(ConnectionConfig target, List<DiffItem> itemsToSync)
        {
            if (itemsToSync == null || itemsToSync.Count == 0)
            {
                return new RollbackResult
                {
                    Success = false,
                    Message = "No items specified for rollback script generation.",
                    RollbackScript = ""
                };
            }

            var sb = new StringBuilder();
            sb.AppendLine("/*");
            sb.AppendLine("   SQL Schema Rollback (Undo) Script");
            sb.AppendLine($"   Generated: {DateTime.Now}");
            sb.AppendLine($"   Target Database: {target.Database}");
            sb.AppendLine("   Purpose: Reverts target database to its previous state prior to synchronization.");
            sb.AppendLine("*/");
            sb.AppendLine();
            sb.AppendLine("SET NUMERIC_ROUNDABORT OFF;");
            sb.AppendLine("SET ANSI_PADDING, ANSI_WARNINGS, CONCAT_NULL_YIELDS_NULL, ARITHABORT, QUOTED_IDENTIFIER, ANSI_NULLS ON;");
            sb.AppendLine("GO");
            sb.AppendLine("BEGIN TRANSACTION;");
            sb.AppendLine("GO");

            // 1. Revert newly added items (OnlyInSource) -> Drop them from Target
            var createdItems = itemsToSync.Where(i => i.Status == DiffStatus.OnlyInSource).ToList();
            
            // Drop routines and views first
            foreach (var item in createdItems.Where(i => i.Type != "Table"))
            {
                sb.AppendLine($"-- Drop newly added {item.Type}: {item.Name}");
                if (!string.IsNullOrWhiteSpace(item.RollbackScript))
                {
                    sb.AppendLine(item.RollbackScript);
                }
                else
                {
                    string dropType = item.Type.Equals("Stored Procedure", StringComparison.OrdinalIgnoreCase) ? "PROCEDURE" :
                                      item.Type.Equals("Function", StringComparison.OrdinalIgnoreCase) ? "FUNCTION" :
                                      item.Type.Equals("View", StringComparison.OrdinalIgnoreCase) ? "VIEW" : item.Type.ToUpper();
                    sb.AppendLine($"IF OBJECT_ID('{item.Name}') IS NOT NULL");
                    sb.AppendLine($"    DROP {dropType} {item.Name};");
                }
                sb.AppendLine("GO");
            }

            // Drop newly added tables
            foreach (var item in createdItems.Where(i => i.Type == "Table"))
            {
                sb.AppendLine($"-- Drop newly added Table: {item.Name}");
                if (!string.IsNullOrWhiteSpace(item.RollbackScript))
                {
                    sb.AppendLine(item.RollbackScript);
                }
                else
                {
                    sb.AppendLine($"IF OBJECT_ID('{item.Name}', 'U') IS NOT NULL");
                    sb.AppendLine($"    DROP TABLE {item.Name};");
                }
                sb.AppendLine("GO");
            }

            // 2. Revert modified items (Different) -> Restore original Target definitions
            var modifiedItems = itemsToSync.Where(i => i.Status == DiffStatus.Different).ToList();
            
            // Rollback table alterations first (drop newly added columns/indexes/FKs, restore modified columns, re-add dropped columns)
            foreach (var item in modifiedItems.Where(i => i.Type == "Table"))
            {
                sb.AppendLine($"-- Revert table alterations for: {item.Name}");
                if (!string.IsNullOrWhiteSpace(item.RollbackScript))
                {
                    sb.AppendLine(item.RollbackScript);
                    sb.AppendLine("GO");
                }
            }

            // Rollback views and routines next (CREATE OR ALTER with original Target definition)
            foreach (var item in modifiedItems.Where(i => i.Type != "Table"))
            {
                sb.AppendLine($"-- Restore previous definition for: {item.Name} ({item.Type})");
                if (!string.IsNullOrWhiteSpace(item.RollbackScript))
                {
                    sb.AppendLine(item.RollbackScript);
                    sb.AppendLine("GO");
                }
                else if (!string.IsNullOrWhiteSpace(item.TargetDdl))
                {
                    string restoreDdl = item.TargetDdl;
                    var trimmedDdl = restoreDdl.TrimStart();
                    if (item.Type == "View" && trimmedDdl.StartsWith("CREATE VIEW", StringComparison.OrdinalIgnoreCase))
                    {
                        restoreDdl = System.Text.RegularExpressions.Regex.Replace(trimmedDdl, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    }
                    else if (item.Type == "Stored Procedure")
                    {
                        if (trimmedDdl.StartsWith("CREATE PROCEDURE", StringComparison.OrdinalIgnoreCase) || trimmedDdl.StartsWith("CREATE PROC", StringComparison.OrdinalIgnoreCase))
                            restoreDdl = System.Text.RegularExpressions.Regex.Replace(trimmedDdl, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    }
                    else if (item.Type == "Function" && trimmedDdl.StartsWith("CREATE FUNCTION", StringComparison.OrdinalIgnoreCase))
                    {
                        restoreDdl = System.Text.RegularExpressions.Regex.Replace(trimmedDdl, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    }

                    sb.AppendLine(restoreDdl);
                    sb.AppendLine("GO");
                }
            }

            // 3. Recreate dropped items (OnlyInTarget) -> Recreate from original TargetDdl
            var droppedItems = itemsToSync.Where(i => i.Status == DiffStatus.OnlyInTarget).ToList();
            
            // Recreate tables first
            foreach (var item in droppedItems.Where(i => i.Type == "Table"))
            {
                if (!string.IsNullOrWhiteSpace(item.RollbackScript))
                {
                    sb.AppendLine($"-- Recreate previously dropped Table: {item.Name}");
                    sb.AppendLine(item.RollbackScript);
                    sb.AppendLine("GO");
                }
                else if (!string.IsNullOrWhiteSpace(item.TargetDdl))
                {
                    sb.AppendLine($"-- Recreate previously dropped Table: {item.Name}");
                    sb.AppendLine(item.TargetDdl);
                    sb.AppendLine("GO");
                }
            }

            // Recreate routines and views
            foreach (var item in droppedItems.Where(i => i.Type != "Table"))
            {
                if (!string.IsNullOrWhiteSpace(item.RollbackScript))
                {
                    sb.AppendLine($"-- Recreate previously dropped {item.Type}: {item.Name}");
                    sb.AppendLine(item.RollbackScript);
                    sb.AppendLine("GO");
                }
                else if (!string.IsNullOrWhiteSpace(item.TargetDdl))
                {
                    sb.AppendLine($"-- Recreate previously dropped {item.Type}: {item.Name}");
                    sb.AppendLine(item.TargetDdl);
                    sb.AppendLine("GO");
                }
            }

            sb.AppendLine("COMMIT TRANSACTION;");
            sb.AppendLine("GO");

            return new RollbackResult
            {
                Success = true,
                Message = "Rollback script generated successfully.",
                RollbackScript = sb.ToString()
            };
        }
    }
}
