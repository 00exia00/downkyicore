using System;
using System.Collections.Immutable;
using DownKyi.Core.BiliApi.BiliUtils;
using DownKyi.Domain.Downloads;
using DownKyi.Presentation;
using DownKyi.ViewModels.DownloadManager;

namespace DownKyi.Services.Download;

internal static class DownloadDuplicateQueryFactory
{
    public static DownloadDuplicateQuery Create(
        VideoPage page,
        VideoQuality videoQuality,
        DownloadContentSelection? content = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(videoQuality);
        var audio = PlaybackQualityCatalog.GetAudioQualities()
            .FirstOrDefault(quality => quality.Name == page.AudioQualityFormat);
        return new DownloadDuplicateQuery(
            new DownloadMediaIdentity(
                page.Bvid,
                page.Avid,
                page.Cid,
                page.EpisodeId,
                page.Page,
                page.Order),
            videoQuality.Quality,
            videoQuality.SelectedVideoCodec,
            new DownloadQuality(audio?.Id ?? 0, page.AudioQualityFormat),
            page.PlayUrl?.Dash != null)
        {
            RequestedAssets = content == null ? null : new Dictionary<string, bool>
            {
                ["downloadAudio"] = content.Audio,
                ["downloadVideo"] = content.Video,
                ["downloadDanmaku"] = content.Danmaku,
                ["downloadSubtitle"] = content.Subtitle,
                ["downloadCover"] = content.Cover
            }.ToImmutableDictionary(StringComparer.Ordinal)
        };
    }

    public static DownloadDuplicateQuery Create(DownloadingItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var downloadBase = item.DownloadBase
            ?? throw new ArgumentException("A download draft requires base metadata.", nameof(item));
        return new DownloadDuplicateQuery(
            new DownloadMediaIdentity(
                downloadBase.Bvid,
                downloadBase.Avid,
                downloadBase.Cid,
                downloadBase.EpisodeId,
                downloadBase.Page,
                downloadBase.Order),
            downloadBase.Resolution.Id,
            downloadBase.VideoCodecName,
            new DownloadQuality(downloadBase.AudioCodec.Id, downloadBase.AudioCodec.Name),
            item.PlayUrl?.Dash != null)
        {
            RequestedAssets = downloadBase.NeedDownloadContent.ToImmutableDictionary(StringComparer.Ordinal)
        };
    }
}
