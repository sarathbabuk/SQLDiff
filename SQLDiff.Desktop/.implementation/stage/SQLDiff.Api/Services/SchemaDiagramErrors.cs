using System.ComponentModel;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;

namespace SQLDiff.Api.Services;

public enum DiagramReadStage { Configuration, Connection, DatabaseInfo, Tables, Columns, PrimaryKeys, ForeignKeys, Graph }
public sealed class DiagramReadException(DiagramReadStage stage, Exception inner) : Exception("Schema diagram metadata operation failed.", inner) { public DiagramReadStage Stage { get; } = stage; }
public sealed class DiagramProviderMismatchException(string reportedProvider) : Exception("Database provider mismatch.") { public string ReportedProvider { get; } = reportedProvider; }
public sealed record DiagramFailure(string Code, string Message, string Stage, string? DatabaseErrorCode);

public static class SchemaDiagramErrors
{
    public static DiagramFailure Describe(Exception exception)
    {
        var chain = new List<Exception>(); for (Exception? current = exception; current != null; current = current.InnerException) chain.Add(current);
        var stage = chain.OfType<DiagramReadException>().FirstOrDefault()?.Stage ?? DiagramReadStage.Graph;
        var sql = chain.OfType<SqlException>().FirstOrDefault(); var mysql = chain.OfType<MySqlException>().FirstOrDefault(); var pg = chain.OfType<PostgresException>().FirstOrDefault();
        int? number = sql?.Number ?? mysql?.Number;
        string? state = pg?.SqlState is { } s && Regex.IsMatch(s, "^[A-Z0-9]{5}$", RegexOptions.CultureInvariant) ? s : null;
        string? error = state ?? number?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        DiagramFailure Fail(string code, string message) => new(code, message, stage.ToString(), error);
        if (stage == DiagramReadStage.Configuration)
            return chain.Any(e => e is CryptographicException) ? Fail("SavedCredentialUnavailable", "The saved credential could not be unlocked. Re-enter the password under the current Windows account or select a matching saved profile.") :
                Fail("ConnectionSettings", "Check the provider, port and authentication settings. If using a saved profile, reselect it or re-enter the password after changing connection or TLS settings.");
        if (chain.OfType<DiagramProviderMismatchException>().FirstOrDefault() is { } mismatch)
            return Fail("ProviderMismatch", mismatch.ReportedProvider == "MariaDb" ? "The server reports MariaDB. Select the MariaDB provider and retry." : "The server reports MySQL. Select the MySQL provider and retry.");
        if (number is 18456 or 18452 or 1045 || state is "28P01" or "28000") return Fail("AuthenticationFailed", "Database authentication failed. Verify the selected account or saved profile and re-enter its password if needed.");
        if (number is 4060 or 911 or 1049 || state == "3D000") return Fail("DatabaseUnavailable", "The database name is invalid, unavailable, or inaccessible to this account. Select the correct database and verify access.");
        if (chain.Any(e => e is AuthenticationException || e is Win32Exception w && w.NativeErrorCode is -2146893019 or -2146762487 or -2146762486) || number is -2146893019 or -2146762487 or -2146762486)
            return Fail("TlsValidationFailed", "TLS negotiation or certificate validation failed. Verify the server name, trusted certificate chain and connection encryption settings.");
        if (number is 229 or 230 or 262 or 297 or 300 or 1044 or 1142 or 1227 || state == "42501")
            return Fail("MetadataPermissionDenied", "This account cannot access the selected database or its table/key metadata. Ask the database owner to grant appropriate metadata visibility for the intended tables, then refresh.");
        if (number == -2 || chain.Any(e => e is TimeoutException or OperationCanceledException)) return Fail("MetadataTimeout", "The connection or metadata query timed out. Check network connectivity and server load, then retry.");
        if (number is 2 or 26 or 40 or 53 or 64 or 10060 or 10061 or 11001 or 1042 or 2003 or 2005 || chain.Any(e => e is SocketException))
            return Fail("ConnectionFailed", "The database server could not be reached. Check the host, instance/port and network access, then run Test Connection.");
        if (stage == DiagramReadStage.Connection) return Fail("ConnectionFailed", "The database connection could not be opened. Check the selected connection and run Test Connection again; use the database error code and reference for further diagnosis.");
        return Fail("MetadataReadFailed", $"The {stage switch { DiagramReadStage.ForeignKeys => "foreign-key", DiagramReadStage.PrimaryKeys => "primary-key", DiagramReadStage.Columns => "column", DiagramReadStage.Tables => "table", _ => "schema" }} metadata operation failed. Refresh after schema changes finish. If it persists, share the error code and reference shown here.");
    }
}
