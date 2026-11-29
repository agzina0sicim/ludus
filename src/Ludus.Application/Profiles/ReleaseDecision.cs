using Ludus.Application.Releases;
using Ludus.Domain.Activity;
using Ludus.Domain.Library;
using Ludus.Domain.Profiles;

namespace Ludus.Application.Profiles;

public enum RejectionCode
{
    RegionExcluded, RegionNotAllowed, BetaRejected, DemoRejected, PrototypeRejected, FormatNotAllowed,
    BelowMinimumScore, UpgradesDisabled, CutoffReached, NotAnUpgrade, Blocklisted, Cooldown,
    UpdatesDisabled, DlcDisabled, InvalidCustomFormat, AmbiguousRelease, TitleMismatch, NotMonitored,
    InsufficientSeeders, DownloadUnavailable, CategoryMismatch, TooYoung, TooLarge
}

public sealed record RejectionReason(RejectionCode Code, string MessageEn, string? Detail = null);
public sealed record FormatScore(long CustomFormatId, string Name, int Score);
public sealed record ReleaseDecision(int Score, IReadOnlyList<FormatScore> Formats, IReadOnlyList<RejectionReason> Rejections)
{
    public bool Accepted => Rejections.Count == 0;
}

public sealed record ReleaseEvaluationContext(QualityProfile Profile, Platform Platform)
{
    public Game? Game { get; init; }
    public IReadOnlyList<GameFile> ExistingFiles { get; init; } = [];
    public IReadOnlyList<ReleaseBlock> Blocks { get; init; } = [];
    public string? ReleaseFingerprint { get; init; }
    public DateTime NowUtc { get; init; } = DateTime.UtcNow;
    public bool Automatic { get; init; }
}

public static class RejectionReasons
{
    public static RejectionReason Create(RejectionCode code, string? detail = null)
    {
        var message = code switch
        {
            RejectionCode.RegionExcluded => "Region excluded",
            RejectionCode.RegionNotAllowed => "No allowed region found",
            RejectionCode.BetaRejected => "Beta rejected",
            RejectionCode.DemoRejected => "Demo rejected",
            RejectionCode.PrototypeRejected => "Prototype rejected",
            RejectionCode.FormatNotAllowed => "File extension is not allowed for this platform",
            RejectionCode.BelowMinimumScore => "Below minimum score",
            RejectionCode.UpgradesDisabled => "Upgrades disabled",
            RejectionCode.CutoffReached => "Upgrade cutoff already reached",
            RejectionCode.NotAnUpgrade => "Release is not an upgrade",
            RejectionCode.Blocklisted => "Release permanently blocklisted",
            RejectionCode.Cooldown => "Release on cooldown",
            RejectionCode.UpdatesDisabled => "Updates disabled",
            RejectionCode.DlcDisabled => "DLC disabled",
            RejectionCode.InvalidCustomFormat => "Invalid custom format rule",
            RejectionCode.AmbiguousRelease => "Release cannot be identified unambiguously",
            RejectionCode.TitleMismatch => "Release does not match this game",
            RejectionCode.NotMonitored => "Game or platform is not monitored",
            RejectionCode.InsufficientSeeders => "Insufficient seeders",
            RejectionCode.DownloadUnavailable => "No valid download link",
            RejectionCode.CategoryMismatch => "Indexer category does not match the platform",
            RejectionCode.TooYoung => "Release is too young",
            RejectionCode.TooLarge => "Release exceeds the maximum size",
            _ => throw new ArgumentOutOfRangeException(nameof(code))
        };
        return new RejectionReason(code, message, detail);
    }
}
