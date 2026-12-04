using System.Security.Cryptography;
using System.Text.Json;
using Ludus.Infrastructure.Imports;

namespace Ludus.Infrastructure.Operations;

public sealed record LibraryOperationItem(long? RootId, string Path, string Outcome, string Code,
    string? Target = null, string? Sha1 = null, long? GameId = null, string? Verification = null);

public sealed record LibraryOperationReport(int Files, int Added, int Relocated, int Missing, int Skipped,
    string Fingerprint, IReadOnlyList<LibraryOperationItem> Items);

internal sealed class LibraryOperationLog(string operation, Func<LibraryOperationItem, CancellationToken, Task>? progress = null)
{
    private readonly List<LibraryOperationItem> items = [];
    private readonly List<string> state = [];

    public void Observe<T>(T value) => state.Add(JsonSerializer.Serialize(value));

    public async Task AddAsync(LibraryOperationItem item, CancellationToken cancellationToken)
    {
        items.Add(item);
        if (progress is not null) await progress(item, cancellationToken);
    }

    public LibraryOperationReport Finish(int files, int added = 0, int relocated = 0, int missing = 0, int skipped = 0,
        string? expectedFingerprint = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var value in state.Order(StringComparer.Ordinal)) Append(value);
        foreach (var value in items.Select(x => JsonSerializer.Serialize(x)).Order(StringComparer.Ordinal)) Append(value);
        var fingerprint = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (expectedFingerprint is not null && fingerprint != expectedFingerprint)
            throw new ImportException("LibraryPlanChanged", false);
        return new LibraryOperationReport(files, added, relocated, missing, skipped, fingerprint, items.ToArray());

        void Append(string value)
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(operation + ":" + value));
            hash.AppendData("\n"u8);
        }
    }
}
