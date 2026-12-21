using System.Collections.Generic;
using System.Linq;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;
using Xunit;

namespace SQLDiff.Tests
{
    public class SchemaComparisonAndRiskTests
    {
        [Fact]
        public void HighRisk_Detected_When_Table_Dropped()
        {
            var source = new DatabaseSchema();
            var target = new DatabaseSchema();

            target.Tables["[dbo].[Orders]"] = new TableSchema
            {
                SchemaName = "dbo",
                TableName = "Orders",
                DdlText = "CREATE TABLE [dbo].[Orders] ([Id] INT NOT NULL);"
            };

            var result = SchemaComparer.Compare(source, target);

            var droppedItem = result.DiffItems.FirstOrDefault(i => i.Name == "[dbo].[Orders]");
            Assert.NotNull(droppedItem);
            Assert.Equal(DiffStatus.OnlyInTarget, droppedItem.Status);
            Assert.Equal(RiskLevel.High, droppedItem.RiskLevel);
            Assert.Contains(droppedItem.RiskReasons, r => r.Contains("permanently", System.StringComparison.OrdinalIgnoreCase));
            // Check for IF OBJECT_ID existence check
            Assert.Contains("IF OBJECT_ID(N'[dbo].[Orders]', N'U') IS NOT NULL", droppedItem.SyncScript);
        }

        [Fact]
        public void HighRisk_Detected_When_Column_Dropped()
        {
            var source = new DatabaseSchema();
            var target = new DatabaseSchema();

            var srcTable = new TableSchema { SchemaName = "dbo", TableName = "Users" };
            srcTable.Columns.Add(new ColumnSchema { ColumnName = "Id", DataType = "int", IsNullable = false });

            var tgtTable = new TableSchema { SchemaName = "dbo", TableName = "Users" };
            tgtTable.Columns.Add(new ColumnSchema { ColumnName = "Id", DataType = "int", IsNullable = false });
            tgtTable.Columns.Add(new ColumnSchema { ColumnName = "LegacyData", DataType = "varchar", MaxLength = 100, IsNullable = true });

            source.Tables["[dbo].[Users]"] = srcTable;
            target.Tables["[dbo].[Users]"] = tgtTable;

            var result = SchemaComparer.Compare(source, target);

            var diffItem = result.DiffItems.FirstOrDefault(i => i.Name == "[dbo].[Users]");
            Assert.NotNull(diffItem);
            Assert.Equal(DiffStatus.Different, diffItem.Status);
            Assert.Equal(RiskLevel.High, diffItem.RiskLevel);
            Assert.Contains(diffItem.RiskReasons, r => r.Contains("LegacyData") && r.Contains("deleted"));
            // Check for column existence check on drop
            Assert.Contains("IF EXISTS (SELECT 1 FROM sys.columns WHERE name = 'LegacyData'", diffItem.SyncScript);
        }

        [Fact]
        public void ColumnAdd_Contains_NotExists_Condition()
        {
            var source = new DatabaseSchema();
            var target = new DatabaseSchema();

            var srcTable = new TableSchema { SchemaName = "dbo", TableName = "Users" };
            srcTable.Columns.Add(new ColumnSchema { ColumnName = "Id", DataType = "int", IsNullable = false });
            srcTable.Columns.Add(new ColumnSchema { ColumnName = "Age", DataType = "int", IsNullable = true });

            var tgtTable = new TableSchema { SchemaName = "dbo", TableName = "Users" };
            tgtTable.Columns.Add(new ColumnSchema { ColumnName = "Id", DataType = "int", IsNullable = false });

            source.Tables["[dbo].[Users]"] = srcTable;
            target.Tables["[dbo].[Users]"] = tgtTable;

            var result = SchemaComparer.Compare(source, target);

            var diffItem = result.DiffItems.FirstOrDefault(i => i.Name == "[dbo].[Users]");
            Assert.NotNull(diffItem);
            Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE name = 'Age'", diffItem.SyncScript);
        }

        [Fact]
        public void HighRisk_Detected_When_Column_Length_Shortened()
        {
            var source = new DatabaseSchema();
            var target = new DatabaseSchema();

            var srcTable = new TableSchema { SchemaName = "dbo", TableName = "Customers" };
            srcTable.Columns.Add(new ColumnSchema { ColumnName = "Code", DataType = "varchar", MaxLength = 20, IsNullable = false });

            var tgtTable = new TableSchema { SchemaName = "dbo", TableName = "Customers" };
            tgtTable.Columns.Add(new ColumnSchema { ColumnName = "Code", DataType = "varchar", MaxLength = 50, IsNullable = false });

            source.Tables["[dbo].[Customers]"] = srcTable;
            target.Tables["[dbo].[Customers]"] = tgtTable;

            var result = SchemaComparer.Compare(source, target);

            var diffItem = result.DiffItems.FirstOrDefault(i => i.Name == "[dbo].[Customers]");
            Assert.NotNull(diffItem);
            Assert.Equal(DiffStatus.Different, diffItem.Status);
            Assert.Equal(RiskLevel.High, diffItem.RiskLevel);
            Assert.Contains(diffItem.RiskReasons, r => r.Contains("truncation", System.StringComparison.OrdinalIgnoreCase));
            // Check for column existence check on alter
            Assert.Contains("IF EXISTS (SELECT 1 FROM sys.columns WHERE name = 'Code'", diffItem.SyncScript);
        }

        [Fact]
        public void LowRisk_Detected_When_Adding_New_Table_With_Existence_Check()
        {
            var source = new DatabaseSchema();
            var target = new DatabaseSchema();

            var newTable = new TableSchema
            {
                SchemaName = "dbo",
                TableName = "NewFeature"
            };
            newTable.Columns.Add(new ColumnSchema { ColumnName = "Id", DataType = "int", IsNullable = false });
            newTable.DdlText = SchemaReader.GenerateTableDdl(newTable);

            source.Tables["[dbo].[NewFeature]"] = newTable;

            var result = SchemaComparer.Compare(source, target);

            var newItem = result.DiffItems.FirstOrDefault(i => i.Name == "[dbo].[NewFeature]");
            Assert.NotNull(newItem);
            Assert.Equal(DiffStatus.OnlyInSource, newItem.Status);
            Assert.Equal(RiskLevel.Low, newItem.RiskLevel);
            // Verify table creation has IF OBJECT_ID ... IS NULL
            Assert.Contains("IF OBJECT_ID(N'[dbo].[NewFeature]', N'U') IS NULL", newItem.SyncScript);
        }

        [Fact]
        public void RollbackScript_Generates_Inverses_Accurately()
        {
            var target = new ConnectionConfig { Server = "localhost", Database = "AppDB" };
            var itemsToSync = new List<DiffItem>
            {
                new DiffItem
                {
                    Id = "table_1",
                    Name = "[dbo].[NewTable]",
                    Type = "Table",
                    Status = DiffStatus.OnlyInSource,
                    SourceDdl = "CREATE TABLE [dbo].[NewTable] ([Id] INT);",
                    TargetDdl = ""
                },
                new DiffItem
                {
                    Id = "view_1",
                    Name = "[dbo].[vw_Summary]",
                    Type = "View",
                    Status = DiffStatus.Different,
                    SourceDdl = "CREATE VIEW [dbo].[vw_Summary] AS SELECT 1 AS Col;",
                    TargetDdl = "CREATE VIEW [dbo].[vw_Summary] AS SELECT 0 AS Col;"
                },
                new DiffItem
                {
                    Id = "table_2",
                    Name = "[dbo].[DeletedTable]",
                    Type = "Table",
                    Status = DiffStatus.OnlyInTarget,
                    SourceDdl = "",
                    TargetDdl = "CREATE TABLE [dbo].[DeletedTable] ([Id] INT NOT NULL);"
                }
            };

            var rollback = RollbackScriptGenerator.Generate(target, itemsToSync);

            Assert.True(rollback.Success);
            // 1. Should drop the created table with existence check
            Assert.Contains("DROP TABLE [dbo].[NewTable];", rollback.RollbackScript);
            // 2. Should restore the modified view using CREATE OR ALTER
            Assert.Contains("CREATE OR ALTER VIEW [dbo].[vw_Summary] AS SELECT 0 AS Col;", rollback.RollbackScript);
            // 3. Should recreate the dropped table from its target definition
            Assert.Contains("CREATE TABLE [dbo].[DeletedTable]", rollback.RollbackScript);
        }

        [Fact]
        public void Table_Difference_Generates_Granular_Inverse_RollbackScript()
        {
            var source = new DatabaseSchema();
            var target = new DatabaseSchema();

            var srcTable = new TableSchema { SchemaName = "dbo", TableName = "Employees" };
            srcTable.Columns.Add(new ColumnSchema { ColumnName = "Id", DataType = "int", IsNullable = false });
            srcTable.Columns.Add(new ColumnSchema { ColumnName = "NewCol", DataType = "nvarchar", MaxLength = 100, IsNullable = true });
            srcTable.Columns.Add(new ColumnSchema { ColumnName = "ModifiedCol", DataType = "varchar", MaxLength = 50, IsNullable = false });

            var tgtTable = new TableSchema { SchemaName = "dbo", TableName = "Employees" };
            tgtTable.Columns.Add(new ColumnSchema { ColumnName = "Id", DataType = "int", IsNullable = false });
            tgtTable.Columns.Add(new ColumnSchema { ColumnName = "OldCol", DataType = "int", IsNullable = true });
            tgtTable.Columns.Add(new ColumnSchema { ColumnName = "ModifiedCol", DataType = "varchar", MaxLength = 200, IsNullable = true });

            source.Tables["[dbo].[Employees]"] = srcTable;
            target.Tables["[dbo].[Employees]"] = tgtTable;

            var result = SchemaComparer.Compare(source, target);

            var diffItem = result.DiffItems.FirstOrDefault(i => i.Name == "[dbo].[Employees]");
            Assert.NotNull(diffItem);
            Assert.Equal(DiffStatus.Different, diffItem.Status);

            // Forward sync:
            // - Adds NewCol
            // - Drops OldCol
            // - Alters ModifiedCol to varchar(50) NOT NULL
            Assert.Contains("ADD [NewCol]", diffItem.SyncScript);
            Assert.Contains("DROP COLUMN [OldCol]", diffItem.SyncScript);
            Assert.Contains("ALTER COLUMN [ModifiedCol] varchar(50) NOT NULL", diffItem.SyncScript);

            // Rollback script:
            // - Drops NewCol
            // - Restores OldCol (int NULL)
            // - Alters ModifiedCol back to varchar(200) NULL
            Assert.Contains("DROP COLUMN [NewCol]", diffItem.RollbackScript);
            Assert.Contains("ADD [OldCol] int NULL", diffItem.RollbackScript);
            Assert.Contains("ALTER COLUMN [ModifiedCol] varchar(200) NULL", diffItem.RollbackScript);

            // Verify consolidated rollback generation for this modified table
            var targetConfig = new ConnectionConfig { Server = "localhost", Database = "HR" };
            var consolidatedRollback = RollbackScriptGenerator.Generate(targetConfig, new List<DiffItem> { diffItem });
            Assert.True(consolidatedRollback.Success);
            Assert.Contains("DROP COLUMN [NewCol]", consolidatedRollback.RollbackScript);
            Assert.Contains("ADD [OldCol] int NULL", consolidatedRollback.RollbackScript);
            Assert.Contains("ALTER COLUMN [ModifiedCol] varchar(200) NULL", consolidatedRollback.RollbackScript);
            // MUST NOT contain CREATE TABLE for modified table
            Assert.DoesNotContain("CREATE TABLE [dbo].[Employees]", consolidatedRollback.RollbackScript);
        }
    }
}
