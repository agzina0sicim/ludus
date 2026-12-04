using Ludus.Application.Verification;
using Ludus.Domain.Common;
using Ludus.Domain.Library;

namespace Ludus.Infrastructure.Verification;

internal sealed record MediaMatch(VerificationResult File, VerificationResult Content);

internal sealed record MediaProbeSet(DatProbe Raw, IReadOnlyList<DatProbe[]> Parts)
{
    public IEnumerable<DatProbe> Probes => Parts.SelectMany(x => x).Prepend(Raw);

    public MediaMatch Evaluate(IReadOnlyDictionary<DatProbe, VerificationResult> verified)
    {
        var physical = verified[Raw];
        if (Parts.Count == 0) return new(physical, new(VerificationStatus.Unverified, "NoContentEvidence", []));

        var results = Parts.Select(group =>
        {
            var matches = group.Select(x => verified[x]).ToArray();
            var good = matches.Where(x => x.Status == VerificationStatus.VerifiedGoodDump).ToArray();
            if (good.Length != 0)
                return new VerificationResult(VerificationStatus.VerifiedGoodDump, "VerifiedGoodDump",
                    good.SelectMany(x => x.Matches).DistinctBy(x => x.DatRomId).ToArray());
            return matches.FirstOrDefault(x => x.Status == VerificationStatus.Modified) ?? matches[0];
        }).ToArray();
        if (results.Length == 1) return new(physical, results[0]);
        var proven = results.SelectMany(x => x.Matches).DistinctBy(x => x.DatRomId).ToArray();
        var bad = results.FirstOrDefault(x => x.Status == VerificationStatus.Modified);
        if (bad is not null) return new(physical, new(VerificationStatus.Modified, bad.ReasonCode, proven));
        if (results.All(x => x.Status == VerificationStatus.VerifiedGoodDump))
            return new(physical, new(VerificationStatus.VerifiedGoodDump, "ArchivePayloadsVerified", proven));
        return new(physical, new(VerificationStatus.Unverified, proven.Length > 0 ? "PartialPayloadMatch" : "NoDatMatch", proven));
    }

    public static MediaProbeSet For(string path, Platform platform, FileObservation observation, bool track = false,
        bool expectedName = true)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var archive = extension is ".zip" or ".7z";
        var name = expectedName ? Path.GetFileNameWithoutExtension(path) : null;
        var raw = new DatProbe(platform.Id, DatEntryKind.Rom, DatDigest.From(observation.Hashes),
            archive || extension is ".chd" or ".rvz" or ".cue" or ".gdi" or ".m3u" ? null : name);
        var parts = new List<DatProbe[]>();
        foreach (var member in observation.Evidence.Payloads)
        {
            var memberExtension = Path.GetExtension(member.Name);
            if (archive && (Ancillary.Contains(memberExtension) || platform.Slug != "arcade"
                && !platform.AllowedExtensions.Contains(memberExtension, StringComparer.OrdinalIgnoreCase))) continue;
            if (member.PlatformSlug is not null && member.PlatformSlug != platform.Slug && !track) continue;
            var canonical = archive ? Path.GetFileNameWithoutExtension(member.Name) : name;
            var payload = new DatProbe(platform.Id, member.Kind, member.Digest, canonical);
            if (member.AlsoMatchRom)
                parts.Add([payload, payload with { Kind = DatEntryKind.Rom }]);
            else if (!archive && member.Kind == DatEntryKind.Rom && member.Digest != raw.Digest)
                parts.Add([payload, raw]);
            else parts.Add([payload]);
        }
        return new(raw, parts);
    }

    private static readonly HashSet<string> Ancillary = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".nfo", ".jpg", ".jpeg", ".png", ".pdf", ".xml", ".sfv", ".diz", ".url"
    };
}
