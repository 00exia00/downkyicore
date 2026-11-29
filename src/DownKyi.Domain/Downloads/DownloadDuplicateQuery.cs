namespace DownKyi.Domain.Downloads;

/// <summary>
/// Identifies requested content independently of output paths, quality and encoding.
/// Quality fields remain in the constructor for compatibility with existing callers.
/// </summary>
public sealed record DownloadDuplicateQuery(
    DownloadMediaIdentity Media,
    int ResolutionId,
    string VideoCodecName,
    DownloadQuality AudioCodec,
    bool MatchAudioCodec)
{
    public System.Collections.Immutable.ImmutableDictionary<string, bool>? RequestedAssets { get; init; }

    public bool Matches(DownloadTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return Matches(
            task.Metadata.Media,
            task.Metadata.Resolution.Id,
            task.Metadata.VideoCodecName,
            task.Metadata.AudioCodec,
            task.Plan.RequestedAssets);
    }

    public bool Matches(
        DownloadMediaIdentity candidateMedia,
        int candidateResolutionId,
        string candidateVideoCodecName,
        DownloadQuality candidateAudioCodec,
        IReadOnlyDictionary<string, bool>? candidateAssets = null)
    {
        ArgumentNullException.ThrowIfNull(candidateMedia);
        ArgumentNullException.ThrowIfNull(candidateVideoCodecName);
        ArgumentNullException.ThrowIfNull(candidateAudioCodec);

        if (!HasSameContent(candidateAssets) || !IsSameMedia(Media, candidateMedia))
        {
            return false;
        }

        return true;
    }

    private bool HasSameContent(IReadOnlyDictionary<string, bool>? candidateAssets)
    {
        if (RequestedAssets == null)
        {
            return true;
        }

        return candidateAssets != null
               && RequestedAssets.All(entry => entry.Value ==
                   (candidateAssets.TryGetValue(entry.Key, out var requested) && requested))
               && candidateAssets.All(entry => entry.Value ==
                   (RequestedAssets.TryGetValue(entry.Key, out var requested) && requested));
    }

    private static bool IsSameMedia(
        DownloadMediaIdentity requested,
        DownloadMediaIdentity candidate)
    {
        // CID is the historical identity used by DownKyi. Keep it authoritative when both
        // records have one so legacy rows with missing BVID/episode metadata still match.
        if (requested.Cid > 0 && candidate.Cid > 0)
        {
            return requested.Cid == candidate.Cid;
        }

        if (requested.EpisodeId > 0 && candidate.EpisodeId > 0)
        {
            return requested.EpisodeId == candidate.EpisodeId;
        }

        if (!string.IsNullOrWhiteSpace(requested.Bvid)
            && !string.IsNullOrWhiteSpace(candidate.Bvid)
            && requested.Bvid.Equals(candidate.Bvid, StringComparison.OrdinalIgnoreCase))
        {
            return HasCompatiblePosition(requested, candidate);
        }

        return requested.Avid > 0
            && candidate.Avid > 0
            && requested.Avid == candidate.Avid
            && HasCompatiblePosition(requested, candidate);
    }

    private static bool HasCompatiblePosition(
        DownloadMediaIdentity requested,
        DownloadMediaIdentity candidate)
    {
        if (requested.Page > 0 && candidate.Page > 0 && requested.Page != candidate.Page)
        {
            return false;
        }

        return requested.Order <= 0
            || candidate.Order <= 0
            || requested.Order == candidate.Order;
    }

}

public sealed record DownloadDuplicateMatches(
    DownloadTask? Active,
    DownloadTask? LatestCompleted);
