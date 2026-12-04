using Ludus.Domain.Common;

namespace Ludus.Domain.Library;

public static class LibraryAvailability
{
    public static GameStatus Evaluate(IEnumerable<GameFile> files, bool checkDiscCount = true)
    {
        var playable = false;
        var missing = false;
        var expectedDiscs = 0;
        var discs = new HashSet<int>();
        foreach (var file in files.Where(x => x.ContentKind == ContentKind.Base))
        {
            if (!file.Missing && file.AvailabilityIssue is not null) return GameStatus.Incomplete;
            missing |= file.Missing && file.Role != FileRole.Playlist;
            if (file.Role is not (FileRole.Rom or FileRole.Descriptor or FileRole.Directory)) continue;
            expectedDiscs = Math.Max(expectedDiscs, file.DiscCount ?? 0);
            if (file.Missing) continue;
            playable = true;
            if (file.DiscNumber is int disc) discs.Add(disc);
        }
        if (checkDiscCount && playable && expectedDiscs > 0 && !Enumerable.Range(1, expectedDiscs).All(discs.Contains)) return GameStatus.Incomplete;
        return playable && !missing ? GameStatus.Available : playable ? GameStatus.Incomplete : GameStatus.Missing;
    }
}
