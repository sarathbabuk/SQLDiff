using Microsoft.AspNetCore.DataProtection;

namespace SQLDiff.Api.Services;

public sealed class PasswordProtector
{
    public const string Prefix = "protected:v1:";
    private readonly IDataProtector _protector;

    public PasswordProtector(string directory, string purpose = "ConnectionProfiles.Password.v1")
    {
        var provider = DataProtectionProvider.Create(new DirectoryInfo(directory), options =>
        {
            options.SetApplicationName("SQLDiff");
            if (OperatingSystem.IsWindows()) options.ProtectKeysWithDpapi();
        });
        _protector = provider.CreateProtector(purpose);
    }

    public string Protect(string value) => string.IsNullOrEmpty(value) ? "" : Prefix + _protector.Protect(value);
    public string Unprotect(string value) => value.StartsWith(Prefix, StringComparison.Ordinal)
        ? _protector.Unprotect(value[Prefix.Length..]) : value;
}
