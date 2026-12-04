using System.Security.Cryptography;
using System.Text;
using Ludus.Infrastructure.Configuration;
using Ludus.Infrastructure.Imports;

namespace Ludus.Api.Security;

public sealed class AccountSetupToken(LudusPaths paths)
{
    public string Path => SafePaths.Within(paths.ConfigDirectory, "account-setup-token");

    public async Task CreateAsync(CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        var permissions = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = permissions;
        var path = Path;
        await using var file = new FileStream(path, options);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, permissions);
        await file.WriteAsync(Encoding.ASCII.GetBytes(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))), cancellationToken);
    }

    public async Task<bool> MatchesAsync(string? supplied, CancellationToken cancellationToken)
    {
        if (supplied?.Length != 64) return false;
        try
        {
            await using var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var expected = new byte[64];
            if (file.Length != expected.Length) return false;
            await file.ReadExactlyAsync(expected, cancellationToken);
            return CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(supplied));
        }
        catch (FileNotFoundException) { return false; }
    }

    public void Delete() => File.Delete(Path);
}
