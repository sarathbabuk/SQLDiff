using SQLDiff.Api.Providers;

namespace SQLDiff.Api.Migrations;

/// <summary>Explicit conservative mappings; no implicit precision reduction or SQL expression translation.</summary>
public static class TypeMapping
{
    public static string Map(DbColumn c, string source, string target)
    {
        if (c.Generated != null) throw new InvalidOperationException("Computed/generated columns require manual conversion.");
        string type = c.DataType.ToLowerInvariant();
        if (source == ProviderIds.SqlServer && target == ProviderIds.MySql)
            return type switch
            {
                "bigint" => "bigint", "int" => "int", "smallint" => "smallint", "tinyint" => "tinyint unsigned", "bit" => "boolean",
                "decimal" or "numeric" => Decimal(c, 38), "money" => "decimal(19,4)", "smallmoney" => "decimal(10,4)",
                "real" => "float", "float" => c.Precision is <= 24 ? "float" : "double",
                "date" => throw new InvalidOperationException("SQL Server dates before year 1000 cannot be represented in MySQL; a reviewed range conversion is required."),
                "datetime" or "smalldatetime" => "datetime(6)",
                "datetime2" => throw new InvalidOperationException("SQL Server datetime2 range/precision requires an explicit reviewed conversion for MySQL."),
                "time" when c.Scale is <= 6 => "time(" + (c.Scale ?? 0) + ")",
                "nvarchar" or "nchar" when c.Length is > 0 and <= 4000 => "varchar(" + c.Length + ") CHARACTER SET utf8mb4 COLLATE utf8mb4_bin",
                "nvarchar" or "nchar" or "ntext" => "longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin",
                "varchar" or "char" or "text" => throw new InvalidOperationException("Code-page text requires an explicit encoding conversion; use a reviewed Unicode source projection."),
                "varbinary" or "binary" when c.Length is > 0 and <= 8000 => "varbinary(" + c.Length + ")",
                "varbinary" or "binary" or "image" => "longblob",
                _ => throw new InvalidOperationException("No qualified lossless mapping for " + c.NativeType + ".")
            };
        if (source == ProviderIds.MySql && target == ProviderIds.SqlServer)
        {
            if (c.NativeType.Contains("unsigned", StringComparison.OrdinalIgnoreCase)) return type switch { "tinyint" => "smallint", "smallint" => "int", "mediumint" => "int", "int" => "bigint", "bigint" => "decimal(20,0)", _ => throw new InvalidOperationException("Unsupported unsigned type.") };
            return type switch
            {
                "bigint" => "bigint", "int" or "mediumint" => "int", "smallint" => "smallint", "tinyint" => "smallint",
                "decimal" or "numeric" => Decimal(c, 38), "float" => "real", "double" => "float(53)",
                "date" => "date", "datetime" => "datetime2(" + (c.Scale ?? 0) + ")",
                "timestamp" => throw new InvalidOperationException("TIMESTAMP timezone semantics require a reviewed UTC conversion."),
                "time" => throw new InvalidOperationException("MySQL TIME supports negative durations and values beyond 24 hours."),
                "varchar" or "char" when c.Length is > 0 and <= 2000 => "nvarchar(" + c.Length * 2 + ") COLLATE Latin1_General_100_BIN2",
                "varchar" or "char" or "tinytext" or "text" or "mediumtext" or "longtext" => "nvarchar(max) COLLATE Latin1_General_100_BIN2",
                "binary" or "varbinary" when c.Length is > 0 and <= 8000 => "varbinary(" + c.Length + ")",
                "binary" or "varbinary" or "tinyblob" or "blob" or "mediumblob" or "longblob" => "varbinary(max)",
                _ => throw new InvalidOperationException("No qualified lossless mapping for " + c.NativeType + ".")
            };
        }
        throw new InvalidOperationException("This cross-engine direction has not been implemented.");
    }
    private static string Decimal(DbColumn c, int max)
    {
        if (c.Precision is not > 0 || c.Precision > max || c.Scale is null || c.Scale > c.Precision || c.Scale < 0) throw new InvalidOperationException("Decimal precision or scale cannot be preserved.");
        return $"decimal({c.Precision},{c.Scale})";
    }
    public static string? DefaultSql(DbColumn c)
    {
        if (c.Default == null || c.Identity) return null;
        string value = c.Default.Trim();
        while (value.StartsWith('(') && value.EndsWith(')')) value = value[1..^1].Trim();
        if (value.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return "NULL";
        if (System.Text.RegularExpressions.Regex.IsMatch(value, @"^[+-]?\d+(\.\d+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            && c.DataType is not ("char" or "varchar" or "nvarchar" or "nchar" or "text" or "ntext" or "date" or "datetime" or "datetime2" or "timestamp" or "time")) return CanonicalValues.NormalizeDecimal(value);
        throw new InvalidOperationException("Only numeric and NULL constant defaults are translated automatically. This default expression requires manual conversion.");
    }
    public static string? RangeCheck(DbColumn c, string source, string quotedTarget)
    {
        if (source == ProviderIds.SqlServer) return c.DataType == "bit" ? quotedTarget + " IN (0,1)" : null;
        if (c.NativeType.Contains("unsigned", StringComparison.OrdinalIgnoreCase))
        {
            string? maximum = c.DataType switch { "tinyint" => "255", "smallint" => "65535", "mediumint" => "16777215", "int" => "4294967295", "bigint" => "18446744073709551615", _ => null };
            return maximum == null ? null : quotedTarget + " BETWEEN 0 AND " + maximum;
        }
        return c.DataType switch { "tinyint" => quotedTarget + " BETWEEN -128 AND 127", "mediumint" => quotedTarget + " BETWEEN -8388608 AND 8388607", _ => null };
    }
}
