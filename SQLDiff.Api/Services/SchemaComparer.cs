using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services
{
    public class SchemaComparer
    {
        public static CompareResult Compare(DatabaseSchema source, DatabaseSchema target)
        {
            var result = new CompareResult();
            result.SourceVersion = source.DatabaseVersion;
            result.TargetVersion = target.DatabaseVersion;
            int additions = 0, modifications = 0, deletions = 0;

            // 1. Compare Tables
            foreach (var srcTableKvp in source.Tables)
            {
                var srcTable = srcTableKvp.Value;
                if (!target.Tables.TryGetValue(srcTableKvp.Key, out var tgtTable))
                {
                    // Only in Source
                    additions++;
                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"table_{srcTable.FullName}",
                        Name = srcTable.FullName,
                        Type = "Table",
                        Status = DiffStatus.OnlyInSource,
                        SourceDdl = srcTable.DdlText,
                        TargetDdl = "",
                        SyncScript = srcTable.DdlText,
                        RollbackScript = $"IF OBJECT_ID(N'{srcTable.FullName}', N'U') IS NOT NULL\n    DROP TABLE {srcTable.FullName};",
                        RiskLevel = RiskLevel.Low,
                        RiskReasons = new List<string> { "Creates a new table." }
                    });
                }
                else
                {
                    // Compare fields inside table
                    bool isDiff = TableHasDifferences(srcTable, tgtTable, out var diffScript, out var rollbackScript, out var riskLevel, out var riskReasons);
                    if (isDiff)
                    {
                        modifications++;
                        result.DiffItems.Add(new DiffItem
                        {
                            Id = $"table_{srcTable.FullName}",
                            Name = srcTable.FullName,
                            Type = "Table",
                            Status = DiffStatus.Different,
                            SourceDdl = srcTable.DdlText,
                            TargetDdl = tgtTable.DdlText,
                            SyncScript = diffScript,
                            RollbackScript = rollbackScript,
                            RiskLevel = riskLevel,
                            RiskReasons = riskReasons
                        });
                    }
                    else
                    {
                        result.DiffItems.Add(new DiffItem
                        {
                            Id = $"table_{srcTable.FullName}",
                            Name = srcTable.FullName,
                            Type = "Table",
                            Status = DiffStatus.Identical,
                            SourceDdl = srcTable.DdlText,
                            TargetDdl = tgtTable.DdlText,
                            SyncScript = "",
                            RollbackScript = "",
                            RiskLevel = RiskLevel.None,
                            RiskReasons = new List<string>()
                        });
                    }
                }
            }

            foreach (var tgtTableKvp in target.Tables)
            {
                if (!source.Tables.ContainsKey(tgtTableKvp.Key))
                {
                    deletions++;
                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"table_{tgtTableKvp.Key}",
                        Name = tgtTableKvp.Key,
                        Type = "Table",
                        Status = DiffStatus.OnlyInTarget,
                        SourceDdl = "",
                        TargetDdl = tgtTableKvp.Value.DdlText,
                        SyncScript = $"IF OBJECT_ID(N'{tgtTableKvp.Value.FullName}', N'U') IS NOT NULL\n    DROP TABLE {tgtTableKvp.Value.FullName};",
                        RollbackScript = tgtTableKvp.Value.DdlText,
                        RiskLevel = RiskLevel.High,
                        RiskReasons = new List<string> { "Table will be dropped permanently. ALL data inside this table will be deleted!" }
                    });
                }
            }

            // 2. Compare Views
            foreach (var srcViewKvp in source.Views)
            {
                var srcView = srcViewKvp.Value;
                if (!target.Views.TryGetValue(srcViewKvp.Key, out var tgtView))
                {
                    additions++;
                    var syncDef = Regex.Replace(srcView.Definition.TrimStart(), @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"view_{srcView.FullName}",
                        Name = srcView.FullName,
                        Type = "View",
                        Status = DiffStatus.OnlyInSource,
                        SourceDdl = srcView.Definition,
                        TargetDdl = "",
                        SyncScript = syncDef,
                        RollbackScript = $"IF OBJECT_ID(N'{srcView.FullName}', N'V') IS NOT NULL\n    DROP VIEW {srcView.FullName};",
                        RiskLevel = RiskLevel.Low,
                        RiskReasons = new List<string> { "Creates a new view." }
                    });
                }
                else if (NormalizeDefinition(srcView.Definition) != NormalizeDefinition(tgtView.Definition))
                {
                    modifications++;
                    // Views can be updated via CREATE OR ALTER
                    string alterDef = srcView.Definition;
                    var trimmedView = alterDef.TrimStart();
                    if (trimmedView.StartsWith("CREATE VIEW", StringComparison.OrdinalIgnoreCase))
                    {
                        alterDef = Regex.Replace(trimmedView, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    }

                    string rollbackDef = tgtView.Definition;
                    var trimmedTgtView = rollbackDef.TrimStart();
                    if (trimmedTgtView.StartsWith("CREATE VIEW", StringComparison.OrdinalIgnoreCase))
                    {
                        rollbackDef = Regex.Replace(trimmedTgtView, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    }

                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"view_{srcView.FullName}",
                        Name = srcView.FullName,
                        Type = "View",
                        Status = DiffStatus.Different,
                        SourceDdl = srcView.Definition,
                        TargetDdl = tgtView.Definition,
                        SyncScript = alterDef,
                        RollbackScript = rollbackDef,
                        RiskLevel = RiskLevel.Medium,
                        RiskReasons = new List<string> { "Existing view definition will be altered." }
                    });
                }
                else
                {
                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"view_{srcView.FullName}",
                        Name = srcView.FullName,
                        Type = "View",
                        Status = DiffStatus.Identical,
                        SourceDdl = srcView.Definition,
                        TargetDdl = tgtView.Definition,
                        SyncScript = "",
                        RollbackScript = "",
                        RiskLevel = RiskLevel.None,
                        RiskReasons = new List<string>()
                    });
                }
            }

            foreach (var tgtViewKvp in target.Views)
            {
                if (!source.Views.ContainsKey(tgtViewKvp.Key))
                {
                    deletions++;
                    var rollbackDef = Regex.Replace(tgtViewKvp.Value.Definition.TrimStart(), @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"view_{tgtViewKvp.Key}",
                        Name = tgtViewKvp.Key,
                        Type = "View",
                        Status = DiffStatus.OnlyInTarget,
                        SourceDdl = "",
                        TargetDdl = tgtViewKvp.Value.Definition,
                        SyncScript = $"IF OBJECT_ID(N'{tgtViewKvp.Value.FullName}', N'V') IS NOT NULL\n    DROP VIEW {tgtViewKvp.Value.FullName};",
                        RollbackScript = rollbackDef,
                        RiskLevel = RiskLevel.Medium,
                        RiskReasons = new List<string> { "Existing view will be dropped." }
                    });
                }
            }

            // 3. Compare Routines (Procedures / Functions)
            foreach (var srcRoutineKvp in source.Routines)
            {
                var srcRoutine = srcRoutineKvp.Value;
                if (!target.Routines.TryGetValue(srcRoutineKvp.Key, out var tgtRoutine))
                {
                    additions++;
                    var syncDef = Regex.Replace(srcRoutine.Definition.TrimStart(), @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    string dropKeyword = srcRoutine.RoutineType == "PROCEDURE" ? "PROCEDURE" : "FUNCTION";
                    string typeCheck = srcRoutine.RoutineType == "PROCEDURE" ? "N'P'" : "";
                    string objectIdCheck = string.IsNullOrEmpty(typeCheck) 
                        ? $"IF OBJECT_ID(N'{srcRoutine.FullName}') IS NOT NULL"
                        : $"IF OBJECT_ID(N'{srcRoutine.FullName}', {typeCheck}) IS NOT NULL";

                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"routine_{srcRoutine.FullName}",
                        Name = srcRoutine.FullName,
                        Type = srcRoutine.RoutineType == "PROCEDURE" ? "Stored Procedure" : "Function",
                        Status = DiffStatus.OnlyInSource,
                        SourceDdl = srcRoutine.Definition,
                        TargetDdl = "",
                        SyncScript = syncDef,
                        RollbackScript = $"{objectIdCheck}\n    DROP {dropKeyword} {srcRoutine.FullName};",
                        RiskLevel = RiskLevel.Low,
                        RiskReasons = new List<string> { $"Creates a new {srcRoutine.RoutineType.ToLower()}." }
                    });
                }
                else if (NormalizeDefinition(srcRoutine.Definition) != NormalizeDefinition(tgtRoutine.Definition))
                {
                    modifications++;
                    string alterDef = srcRoutine.Definition;
                    var trimmedRoutine = alterDef.TrimStart();
                    if (trimmedRoutine.StartsWith("CREATE PROCEDURE", StringComparison.OrdinalIgnoreCase) || trimmedRoutine.StartsWith("CREATE PROC", StringComparison.OrdinalIgnoreCase))
                    {
                        alterDef = Regex.Replace(trimmedRoutine, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    }
                    else if (trimmedRoutine.StartsWith("CREATE FUNCTION", StringComparison.OrdinalIgnoreCase))
                    {
                        alterDef = Regex.Replace(trimmedRoutine, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    }

                    string rollbackDef = tgtRoutine.Definition;
                    var trimmedTgtRoutine = rollbackDef.TrimStart();
                    if (trimmedTgtRoutine.StartsWith("CREATE PROCEDURE", StringComparison.OrdinalIgnoreCase) || trimmedTgtRoutine.StartsWith("CREATE PROC", StringComparison.OrdinalIgnoreCase))
                    {
                        rollbackDef = Regex.Replace(trimmedTgtRoutine, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    }
                    else if (trimmedTgtRoutine.StartsWith("CREATE FUNCTION", StringComparison.OrdinalIgnoreCase))
                    {
                        rollbackDef = Regex.Replace(trimmedTgtRoutine, @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);
                    }

                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"routine_{srcRoutine.FullName}",
                        Name = srcRoutine.FullName,
                        Type = srcRoutine.RoutineType == "PROCEDURE" ? "Stored Procedure" : "Function",
                        Status = DiffStatus.Different,
                        SourceDdl = srcRoutine.Definition,
                        TargetDdl = tgtRoutine.Definition,
                        SyncScript = alterDef,
                        RollbackScript = rollbackDef,
                        RiskLevel = RiskLevel.Medium,
                        RiskReasons = new List<string> { $"Existing {srcRoutine.RoutineType.ToLower()} definition will be altered." }
                    });
                }
                else
                {
                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"routine_{srcRoutine.FullName}",
                        Name = srcRoutine.FullName,
                        Type = srcRoutine.RoutineType == "PROCEDURE" ? "Stored Procedure" : "Function",
                        Status = DiffStatus.Identical,
                        SourceDdl = srcRoutine.Definition,
                        TargetDdl = tgtRoutine.Definition,
                        SyncScript = "",
                        RollbackScript = "",
                        RiskLevel = RiskLevel.None,
                        RiskReasons = new List<string>()
                    });
                }
            }

            foreach (var tgtRoutineKvp in target.Routines)
            {
                if (!source.Routines.ContainsKey(tgtRoutineKvp.Key))
                {
                    deletions++;
                    string dropKeyword = tgtRoutineKvp.Value.RoutineType == "PROCEDURE" ? "PROCEDURE" : "FUNCTION";
                    string typeCheck = tgtRoutineKvp.Value.RoutineType == "PROCEDURE" ? "N'P'" : "";
                    string objectIdCheck = string.IsNullOrEmpty(typeCheck) 
                        ? $"IF OBJECT_ID(N'{tgtRoutineKvp.Value.FullName}') IS NOT NULL"
                        : $"IF OBJECT_ID(N'{tgtRoutineKvp.Value.FullName}', {typeCheck}) IS NOT NULL";

                    var rollbackDef = Regex.Replace(tgtRoutineKvp.Value.Definition.TrimStart(), @"^CREATE\s+(?!OR\s+ALTER\b)", "CREATE OR ALTER ", RegexOptions.IgnoreCase);

                    result.DiffItems.Add(new DiffItem
                    {
                        Id = $"routine_{tgtRoutineKvp.Key}",
                        Name = tgtRoutineKvp.Key,
                        Type = tgtRoutineKvp.Value.RoutineType == "PROCEDURE" ? "Stored Procedure" : "Function",
                        Status = DiffStatus.OnlyInTarget,
                        SourceDdl = "",
                        TargetDdl = tgtRoutineKvp.Value.Definition,
                        SyncScript = $"{objectIdCheck}\n    DROP {dropKeyword} {tgtRoutineKvp.Value.FullName};",
                        RollbackScript = rollbackDef,
                        RiskLevel = RiskLevel.Medium,
                        RiskReasons = new List<string> { $"Existing {tgtRoutineKvp.Value.RoutineType.ToLower()} will be dropped." }
                    });
                }
            }

            result.Summary = $"{additions} items to add, {modifications} to update, {deletions} to remove.";
            result.Fingerprint = ComparisonFingerprint.Create(result);
            return result;
        }

        private static bool TableHasDifferences(TableSchema src, TableSchema tgt, out string diffScript, out string rollbackScript, out RiskLevel riskLevel, out List<string> riskReasons)
        {
            var dropFkStatements = new List<string>();
            var dropIndexStatements = new List<string>();
            var dropColStatements = new List<string>();
            var alterColStatements = new List<string>();
            var addIndexStatements = new List<string>();
            var addFkStatements = new List<string>();
            var defaultStatements = new List<string>();
            var rbDefaultStatements = new List<string>();

            // Rollback counterpart statements (inverse actions)
            var rbDropFkStatements = new List<string>();
            var rbDropIndexStatements = new List<string>();
            var rbDropColStatements = new List<string>();
            var rbAlterColStatements = new List<string>();
            var rbAddColStatements = new List<string>();
            var rbAddIndexStatements = new List<string>();
            var rbAddFkStatements = new List<string>();

            riskReasons = new List<string>();
            riskLevel = RiskLevel.None;
            bool hasDiff = false;

            // 1. Column differences comparison
            foreach (var srcCol in src.Columns)
            {
                var tgtCol = tgt.Columns.FirstOrDefault(c => c.ColumnName.Equals(srcCol.ColumnName, StringComparison.OrdinalIgnoreCase));
                if (tgtCol == null)
                {
                    hasDiff = true;
                    // Forward sync: adds column
                    alterColStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE name = '{srcCol.ColumnName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD [{srcCol.ColumnName}] {GetColumnDefinitionText(srcCol)}{(string.IsNullOrWhiteSpace(srcCol.DefaultValue) ? "" : " DEFAULT " + srcCol.DefaultValue)};");
                    // Rollback: drops newly added column
                    rbDropColStatements.Add(DefaultConstraintScripts.Replace(tgt, srcCol, null));
                    rbDropColStatements.Add($"IF EXISTS (SELECT 1 FROM sys.columns WHERE name = '{srcCol.ColumnName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP COLUMN [{srcCol.ColumnName}];");
                    
                    riskReasons.Add($"Adds column [{srcCol.ColumnName}].");
                    if (riskLevel == RiskLevel.None) riskLevel = RiskLevel.Low;
                }
                else if (srcCol.DataType != tgtCol.DataType || srcCol.MaxLength != tgtCol.MaxLength || srcCol.Precision != tgtCol.Precision || srcCol.Scale != tgtCol.Scale || srcCol.IsNullable != tgtCol.IsNullable)
                {
                    hasDiff = true;
                    // Forward sync: alters column to src definition
                    alterColStatements.Add($"IF EXISTS (SELECT 1 FROM sys.columns WHERE name = '{srcCol.ColumnName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ALTER COLUMN [{srcCol.ColumnName}] {GetColumnDefinitionText(srcCol)};");
                    // Rollback: alters column back to tgt definition
                    rbAlterColStatements.Add($"IF EXISTS (SELECT 1 FROM sys.columns WHERE name = '{tgtCol.ColumnName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ALTER COLUMN [{tgtCol.ColumnName}] {GetColumnDefinitionText(tgtCol)};");

                    // Check for truncation / type risk
                    if (srcCol.MaxLength != -1 && (tgtCol.MaxLength == -1 || srcCol.MaxLength < tgtCol.MaxLength))
                    {
                        riskLevel = RiskLevel.High;
                        riskReasons.Add($"Column [{srcCol.ColumnName}] length reduced from {tgtCol.MaxLength} to {srcCol.MaxLength}. Potential data truncation!");
                    }
                    else if (!srcCol.IsNullable && tgtCol.IsNullable)
                    {
                        if (riskLevel != RiskLevel.High) riskLevel = RiskLevel.Medium;
                        riskReasons.Add($"Column [{srcCol.ColumnName}] changed from NULL to NOT NULL; will fail if existing NULL rows exist.");
                    }
                    else if (!srcCol.DataType.Equals(tgtCol.DataType, StringComparison.OrdinalIgnoreCase))
                    {
                        if (riskLevel != RiskLevel.High) riskLevel = RiskLevel.Medium;
                        riskReasons.Add($"Column [{srcCol.ColumnName}] data type changed from {tgtCol.DataType} to {srcCol.DataType}.");
                    }
                    else
                    {
                        if (riskLevel == RiskLevel.None) riskLevel = RiskLevel.Low;
                        riskReasons.Add($"Column [{srcCol.ColumnName}] definition modified.");
                    }
                }
            }

            // Defaults are separate constraints and must also be compared when the type is unchanged.
            foreach (var srcCol in src.Columns)
            {
                var tgtCol = tgt.Columns.FirstOrDefault(c => c.ColumnName.Equals(srcCol.ColumnName, StringComparison.OrdinalIgnoreCase));
                if (tgtCol != null && SqlDefinitionNormalizer.Normalize(srcCol.DefaultValue) != SqlDefinitionNormalizer.Normalize(tgtCol.DefaultValue))
                {
                    hasDiff = true;
                    defaultStatements.Add(DefaultConstraintScripts.Replace(tgt, srcCol, srcCol.DefaultValue));
                    rbDefaultStatements.Add(DefaultConstraintScripts.Replace(tgt, tgtCol, tgtCol.DefaultValue));
                    if (riskLevel == RiskLevel.None) riskLevel = RiskLevel.Low;
                    riskReasons.Add($"Changes default constraint for [{srcCol.ColumnName}].");
                }
            }

            // Drop columns not in source
            var droppedCols = new List<string>();
            foreach (var tgtCol in tgt.Columns)
            {
                if (!src.Columns.Any(c => c.ColumnName.Equals(tgtCol.ColumnName, StringComparison.OrdinalIgnoreCase)))
                {
                    hasDiff = true;
                    droppedCols.Add(tgtCol.ColumnName);
                    // Drop any attached default before dropping its column.
                    dropColStatements.Add(DefaultConstraintScripts.Replace(tgt, tgtCol, null));
                    // Forward sync: drops column
                    dropColStatements.Add($"IF EXISTS (SELECT 1 FROM sys.columns WHERE name = '{tgtCol.ColumnName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP COLUMN [{tgtCol.ColumnName}];");
                    // Rollback: restores dropped column with original tgt definition
                    rbAddColStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE name = '{tgtCol.ColumnName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD [{tgtCol.ColumnName}] {GetColumnDefinitionText(tgtCol)}{(string.IsNullOrWhiteSpace(tgtCol.DefaultValue) ? "" : " DEFAULT " + tgtCol.DefaultValue)};");
                }
            }

            if (droppedCols.Count > 0)
            {
                riskLevel = RiskLevel.High;
                riskReasons.Add($"Drops column(s): {string.Join(", ", droppedCols.Select(c => $"[{c}]"))}. Existing data will be deleted!");
            }

            // 2. Indexes and Primary Keys Comparison
            foreach (var srcIdx in src.Indexes)
            {
                var tgtIdx = tgt.Indexes.FirstOrDefault(i => i.IndexName.Equals(srcIdx.IndexName, StringComparison.OrdinalIgnoreCase));
                if (tgtIdx == null)
                {
                    hasDiff = true;
                    if (srcIdx.IsPrimaryKey)
                    {
                        addIndexStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = '{srcIdx.IndexName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD CONSTRAINT [{srcIdx.IndexName}] PRIMARY KEY ({string.Join(", ", srcIdx.Columns.Select(c => $"[{c}]"))});");
                        // Rollback: drop added PK constraint
                        rbDropIndexStatements.Add($"IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = '{srcIdx.IndexName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP CONSTRAINT [{srcIdx.IndexName}];");
                        riskReasons.Add($"Adds Primary Key [{srcIdx.IndexName}].");
                        if (riskLevel != RiskLevel.High) riskLevel = RiskLevel.Medium;
                    }
                    else
                    {
                        string uniqueStr = srcIdx.IsUnique ? "UNIQUE " : "";
                        addIndexStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{srcIdx.IndexName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    CREATE {uniqueStr}INDEX [{srcIdx.IndexName}] ON {tgt.FullName} ({string.Join(", ", srcIdx.Columns.Select(c => $"[{c}]"))});");
                        // Rollback: drop added index
                        rbDropIndexStatements.Add($"IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{srcIdx.IndexName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    DROP INDEX [{srcIdx.IndexName}] ON {tgt.FullName};");
                        riskReasons.Add($"Adds index [{srcIdx.IndexName}].");
                        if (riskLevel == RiskLevel.None) riskLevel = RiskLevel.Low;
                    }
                }
                else
                {
                    // Check for structural differences
                    bool isDifferent = srcIdx.IsUnique != tgtIdx.IsUnique ||
                                      srcIdx.IsPrimaryKey != tgtIdx.IsPrimaryKey ||
                                      srcIdx.Columns.Count != tgtIdx.Columns.Count ||
                                      !srcIdx.Columns.SequenceEqual(tgtIdx.Columns, StringComparer.OrdinalIgnoreCase);

                    if (isDifferent)
                    {
                        hasDiff = true;
                        // Forward sync: drops tgtIdx, adds srcIdx
                        if (tgtIdx.IsPrimaryKey)
                        {
                            dropIndexStatements.Add($"IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = '{tgtIdx.IndexName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP CONSTRAINT [{tgtIdx.IndexName}];");
                        }
                        else
                        {
                            dropIndexStatements.Add($"IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{tgtIdx.IndexName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    DROP INDEX [{tgtIdx.IndexName}] ON {tgt.FullName};");
                        }

                        if (srcIdx.IsPrimaryKey)
                        {
                            addIndexStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = '{srcIdx.IndexName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD CONSTRAINT [{srcIdx.IndexName}] PRIMARY KEY ({string.Join(", ", srcIdx.Columns.Select(c => $"[{c}]"))});");
                        }
                        else
                        {
                            string uniqueStr = srcIdx.IsUnique ? "UNIQUE " : "";
                            addIndexStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{srcIdx.IndexName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    CREATE {uniqueStr}INDEX [{srcIdx.IndexName}] ON {tgt.FullName} ({string.Join(", ", srcIdx.Columns.Select(c => $"[{c}]"))});");
                        }

                        // Rollback: drops srcIdx, restores tgtIdx
                        if (srcIdx.IsPrimaryKey)
                        {
                            rbDropIndexStatements.Add($"IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = '{srcIdx.IndexName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP CONSTRAINT [{srcIdx.IndexName}];");
                        }
                        else
                        {
                            rbDropIndexStatements.Add($"IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{srcIdx.IndexName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    DROP INDEX [{srcIdx.IndexName}] ON {tgt.FullName};");
                        }

                        if (tgtIdx.IsPrimaryKey)
                        {
                            rbAddIndexStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = '{tgtIdx.IndexName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD CONSTRAINT [{tgtIdx.IndexName}] PRIMARY KEY ({string.Join(", ", tgtIdx.Columns.Select(c => $"[{c}]"))});");
                        }
                        else
                        {
                            string uniqueStr = tgtIdx.IsUnique ? "UNIQUE " : "";
                            rbAddIndexStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{tgtIdx.IndexName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    CREATE {uniqueStr}INDEX [{tgtIdx.IndexName}] ON {tgt.FullName} ({string.Join(", ", tgtIdx.Columns.Select(c => $"[{c}]"))});");
                        }

                        riskReasons.Add($"Recreates index/constraint [{srcIdx.IndexName}].");
                        if (riskLevel != RiskLevel.High) riskLevel = RiskLevel.Medium;
                    }
                }
            }

            foreach (var tgtIdx in tgt.Indexes)
            {
                if (!src.Indexes.Any(i => i.IndexName.Equals(tgtIdx.IndexName, StringComparison.OrdinalIgnoreCase)))
                {
                    hasDiff = true;
                    // Forward sync: drops tgtIdx
                    if (tgtIdx.IsPrimaryKey)
                    {
                        dropIndexStatements.Add($"IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = '{tgtIdx.IndexName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP CONSTRAINT [{tgtIdx.IndexName}];");
                        // Rollback: restores dropped PK
                        rbAddIndexStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = '{tgtIdx.IndexName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD CONSTRAINT [{tgtIdx.IndexName}] PRIMARY KEY ({string.Join(", ", tgtIdx.Columns.Select(c => $"[{c}]"))});");
                    }
                    else
                    {
                        dropIndexStatements.Add($"IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{tgtIdx.IndexName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    DROP INDEX [{tgtIdx.IndexName}] ON {tgt.FullName};");
                        // Rollback: restores dropped index
                        string uniqueStr = tgtIdx.IsUnique ? "UNIQUE " : "";
                        rbAddIndexStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{tgtIdx.IndexName}' AND object_id = OBJECT_ID(N'{tgt.FullName}'))\n    CREATE {uniqueStr}INDEX [{tgtIdx.IndexName}] ON {tgt.FullName} ({string.Join(", ", tgtIdx.Columns.Select(c => $"[{c}]"))});");
                    }
                    riskReasons.Add($"Drops index [{tgtIdx.IndexName}].");
                    if (riskLevel != RiskLevel.High) riskLevel = RiskLevel.Medium;
                }
            }

            // 3. Foreign Key constraints comparison
            foreach (var srcFk in src.ForeignKeys)
            {
                var tgtFk = tgt.ForeignKeys.FirstOrDefault(f => f.KeyName.Equals(srcFk.KeyName, StringComparison.OrdinalIgnoreCase));
                if (tgtFk == null)
                {
                    hasDiff = true;
                    // Forward sync: adds srcFk
                    addFkStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{srcFk.KeyName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD CONSTRAINT [{srcFk.KeyName}] FOREIGN KEY ({string.Join(", ", srcFk.LocalColumns.ConvertAll(c => $"[{c}]"))}) REFERENCES [{srcFk.ReferencedSchema}].[{srcFk.ReferencedTable}] ({string.Join(", ", srcFk.ReferencedColumns.ConvertAll(c => $"[{c}]"))});");
                    // Rollback: drops added srcFk
                    rbDropFkStatements.Add($"IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{srcFk.KeyName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP CONSTRAINT [{srcFk.KeyName}];");
                    riskReasons.Add($"Adds Foreign Key [{srcFk.KeyName}].");
                    if (riskLevel == RiskLevel.None) riskLevel = RiskLevel.Low;
                }
                else
                {
                    bool fkChanged = srcFk.ReferencedSchema != tgtFk.ReferencedSchema ||
                                     srcFk.ReferencedTable != tgtFk.ReferencedTable ||
                                     srcFk.LocalColumns.Count != tgtFk.LocalColumns.Count ||
                                     srcFk.ReferencedColumns.Count != tgtFk.ReferencedColumns.Count ||
                                     !srcFk.LocalColumns.SequenceEqual(tgtFk.LocalColumns, StringComparer.OrdinalIgnoreCase) ||
                                     !srcFk.ReferencedColumns.SequenceEqual(tgtFk.ReferencedColumns, StringComparer.OrdinalIgnoreCase);

                    if (fkChanged)
                    {
                        hasDiff = true;
                        // Forward sync: drops tgtFk, adds srcFk
                        dropFkStatements.Add($"IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{tgtFk.KeyName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP CONSTRAINT [{tgtFk.KeyName}];");
                        addFkStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{srcFk.KeyName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD CONSTRAINT [{srcFk.KeyName}] FOREIGN KEY ({string.Join(", ", srcFk.LocalColumns.ConvertAll(c => $"[{c}]"))}) REFERENCES [{srcFk.ReferencedSchema}].[{srcFk.ReferencedTable}] ({string.Join(", ", srcFk.ReferencedColumns.ConvertAll(c => $"[{c}]"))});");
                        // Rollback: drops srcFk, restores tgtFk
                        rbDropFkStatements.Add($"IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{srcFk.KeyName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP CONSTRAINT [{srcFk.KeyName}];");
                        rbAddFkStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{tgtFk.KeyName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD CONSTRAINT [{tgtFk.KeyName}] FOREIGN KEY ({string.Join(", ", tgtFk.LocalColumns.ConvertAll(c => $"[{c}]"))}) REFERENCES [{tgtFk.ReferencedSchema}].[{tgtFk.ReferencedTable}] ({string.Join(", ", tgtFk.ReferencedColumns.ConvertAll(c => $"[{c}]"))});");

                        riskReasons.Add($"Alters Foreign Key [{srcFk.KeyName}].");
                        if (riskLevel != RiskLevel.High) riskLevel = RiskLevel.Medium;
                    }
                }
            }

            foreach (var tgtFk in tgt.ForeignKeys)
            {
                if (!src.ForeignKeys.Any(f => f.KeyName.Equals(tgtFk.KeyName, StringComparison.OrdinalIgnoreCase)))
                {
                    hasDiff = true;
                    // Forward sync: drops tgtFk
                    dropFkStatements.Add($"IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{tgtFk.KeyName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} DROP CONSTRAINT [{tgtFk.KeyName}];");
                    // Rollback: restores dropped tgtFk
                    rbAddFkStatements.Add($"IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = '{tgtFk.KeyName}' AND parent_object_id = OBJECT_ID(N'{tgt.FullName}'))\n    ALTER TABLE {tgt.FullName} ADD CONSTRAINT [{tgtFk.KeyName}] FOREIGN KEY ({string.Join(", ", tgtFk.LocalColumns.ConvertAll(c => $"[{c}]"))}) REFERENCES [{tgtFk.ReferencedSchema}].[{tgtFk.ReferencedTable}] ({string.Join(", ", tgtFk.ReferencedColumns.ConvertAll(c => $"[{c}]"))});");

                    riskReasons.Add($"Drops Foreign Key [{tgtFk.KeyName}].");
                    if (riskLevel != RiskLevel.High) riskLevel = RiskLevel.Medium;
                }
            }

            var allStatements = dropFkStatements
                .Concat(dropIndexStatements)
                .Concat(dropColStatements)
                .Concat(alterColStatements)
                .Concat(defaultStatements)
                .Concat(addIndexStatements)
                .Concat(addFkStatements);

            diffScript = string.Join("\n", allStatements);

            // Rollback ordering:
            // 1. Drop added foreign keys
            // 2. Drop added indexes
            // 3. Drop added columns
            // 4. Alter columns back to target types
            // 5. Re-add dropped columns
            // 6. Re-add dropped indexes
            // 7. Re-add dropped foreign keys
            var allRbStatements = rbDropFkStatements
                .Concat(rbDropIndexStatements)
                .Concat(rbDropColStatements)
                .Concat(rbAlterColStatements)
                .Concat(rbAddColStatements)
                .Concat(rbDefaultStatements)
                .Concat(rbAddIndexStatements)
                .Concat(rbAddFkStatements);

            rollbackScript = string.Join("\n", allRbStatements);

            return hasDiff;
        }

        private static string GetColumnDefinitionText(ColumnSchema col)
        {
            var type = col.DataType.ToLower();
            string def = col.DataType;
            if (type == "varchar" || type == "nvarchar" || type == "char" || type == "nchar" || type == "varbinary" || type == "binary")
            {
                string len = col.MaxLength == -1 ? "MAX" : col.MaxLength.ToString();
                if ((type == "nvarchar" || type == "nchar") && col.MaxLength != -1)
                {
                    len = (col.MaxLength / 2).ToString();
                }
                def = $"{col.DataType}({len})";
            }
            else if (type == "decimal" || type == "numeric")
            {
                def = $"{col.DataType}({col.Precision},{col.Scale})";
            }

            if (col.IsIdentity)
            {
                def += " IDENTITY(1,1)";
            }

            def += col.IsNullable ? " NULL" : " NOT NULL";
            return def;
        }

        private static string NormalizeDefinition(string def)
        {
            return SqlDefinitionNormalizer.Normalize(def);
        }
    }
}
