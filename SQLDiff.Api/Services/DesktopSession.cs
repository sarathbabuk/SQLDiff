using System.Security.Cryptography;
using System.Text;

namespace SQLDiff.Api.Services;

public sealed class DesktopSession
{
    public const string Header = "X-SQLDiff-Session";
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public bool Validate(string? candidate) => candidate is { Length: 64 } &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Token), Encoding.ASCII.GetBytes(candidate));
}
