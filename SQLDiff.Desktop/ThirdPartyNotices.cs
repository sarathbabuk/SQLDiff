using System.IO;

namespace SQLDiff.Desktop;

internal static class ThirdPartyNotices
{
    public static byte[] Read()
    {
        using var stream = typeof(ThirdPartyNotices).Assembly.GetManifestResourceStream("SQLDiff.Desktop.ThirdPartyNotices.zip") ?? throw new InvalidOperationException("Bundled third-party notices are missing.");
        using var buffer = new MemoryStream(); stream.CopyTo(buffer); return buffer.ToArray();
    }
}
