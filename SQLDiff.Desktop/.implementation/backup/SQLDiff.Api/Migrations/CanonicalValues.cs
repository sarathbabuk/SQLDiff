using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SQLDiff.Api.Migrations;

public static class CanonicalValues
{
    public static string RowDigest(string previous, IReadOnlyList<object?> values, IReadOnlyList<ColumnMapping> columns)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(previous));
        for (int i = 0; i < values.Count; i++)
        {
            object? value = values[i];
            if (value is null or DBNull) { hash.AppendData([0]); continue; }
            hash.AppendData([1]);
            byte[] bytes;
            if (value is byte[] binary) bytes = binary;
            else
            {
                string text = value switch
                {
                    bool boolean => boolean ? "1" : "0",
                    decimal number => number.ToString("G29", CultureInfo.InvariantCulture),
                    double number => number.ToString("R", CultureInfo.InvariantCulture),
                    float number => number.ToString("R", CultureInfo.InvariantCulture),
                    DateTime date => date.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
                    TimeSpan time => time.ToString("c", CultureInfo.InvariantCulture),
                    IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
                    _ => value.ToString() ?? ""
                };
                // Both decimal and integer columns normalize to the same exact textual representation.
                string target = columns[i].TargetType;
                if (target.StartsWith("decimal", StringComparison.Ordinal) && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var exact)) text = exact.ToString("G29", CultureInfo.InvariantCulture);
                bytes = Encoding.UTF8.GetBytes(text);
            }
            Span<byte> length = stackalloc byte[8]; System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(length, bytes.LongLength);
            hash.AppendData(length); hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
