using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using DownKyi.Application.Diagnostics;
using DownKyi.Core.BiliApi;
using DownKyi.Core.BiliApi.Users.Models;
using DownKyi.Core.BiliApi.Video;
using Newtonsoft.Json;

namespace DownKyi.Services.UserSpace;

internal sealed partial class UserSpacePageCoordinator
{
    private async Task<IReadOnlyDictionary<string, (int PartCount, long Duration)>> LoadPublicationPartSummariesAsync(
        IReadOnlyList<SpacePublicationListVideo> videos, CancellationToken cancellationToken)
    {
        var summaries = new ConcurrentDictionary<string, (int PartCount, long Duration)>(StringComparer.Ordinal);
        var uniqueVideos = videos.Select(video => (Video: video, Identity: GetPublicationVideoIdentity(video)))
            .Where(item => item.Identity != null).DistinctBy(item => item.Identity, StringComparer.Ordinal);
        using var lookupTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lookupTimeout.CancelAfter(TimeSpan.FromSeconds(15));
        await Parallel.ForEachAsync(uniqueVideos, new ParallelOptions
        {
            MaxDegreeOfParallelism = 3,
            CancellationToken = cancellationToken
        }, async (item, token) =>
        {
            try
            {
                lookupTimeout.Token.ThrowIfCancellationRequested();
                summaries[item.Identity!] = await LoadVideoPartSummaryAsync(item.Video, lookupTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                _logger.LogWarningMessage("Publication video part lookup timed out.");
            }
            catch (Exception exception) when (exception is BilibiliApiResponseException or HttpRequestException
                or IOException or TimeoutException or JsonException or OverflowException)
            {
                _logger.LogWarningMessage($"Publication video part summary unavailable; error={exception.GetType().Name}.");
            }
        }).ConfigureAwait(false);
        return summaries;
    }

    private async Task<(int PartCount, long Duration)> LoadVideoPartSummaryAsync(
        SpacePublicationListVideo video, CancellationToken cancellationToken)
    {
        // The page list belongs to this BV/AV only. Season membership does not define its parts.
        var pages = await _client.VideoPagelistAsync(
            string.IsNullOrWhiteSpace(video.Bvid) ? null : video.Bvid,
            video.Aid, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (pages is not { Count: > 0 })
        {
            throw InvalidVideoPartSummary();
        }

        var seenCids = new HashSet<long>();
        var seenPages = new HashSet<int>();
        long duration = 0;
        foreach (var page in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (page == null || page.Cid <= 0 || page.Duration <= 0
                || page.Page < 1 || page.Page > pages.Count
                || !seenCids.Add(page.Cid) || !seenPages.Add(page.Page))
            {
                throw InvalidVideoPartSummary();
            }
            duration = checked(duration + page.Duration);
        }
        return (pages.Count, duration);
    }

    private static string? GetPublicationVideoIdentity(SpacePublicationListVideo video) =>
        !string.IsNullOrWhiteSpace(video.Bvid) ? "bv:" + video.Bvid
            : video.Aid > 0 ? "av:" + video.Aid.ToString(CultureInfo.InvariantCulture) : null;

    private static BilibiliApiResponseException InvalidVideoPartSummary() =>
        new(nameof(LoadVideoPartSummaryAsync), "Video part summary requires a complete, valid page list.");
}
