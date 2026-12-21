using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services;

public static class ComparisonFingerprint
{
    public static string Create(CompareResult result)
    {
        var definitions = result.DiffItems.OrderBy(i => i.Id, StringComparer.Ordinal)
            .Select(i => new { i.Id, i.Status, i.SourceDdl, i.TargetDdl, i.SyncScript });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(definitions))));
    }
}
