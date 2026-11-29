using System;
using System.Threading;
using System.Threading.Tasks;
using DownKyi.Application.Bilibili;
using DownKyi.Core.BiliApi.BiliUtils;
using DownKyi.Core.BiliApi.Sign;
using DownKyi.Core.BiliApi.VideoStream;
using DownKyi.Core.BiliApi.VideoStream.Models;
using DownKyi.Services.Video;

namespace DownKyi.Services.Download;

internal sealed class DownloadPlaybackResolver
{
    private readonly IWbiKeyProvider _wbiKeyProvider;
    private readonly TimeProvider _timeProvider;
    private readonly IBilibiliApiClient _client;

    public DownloadPlaybackResolver(
        IWbiKeyProvider wbiKeyProvider,
        TimeProvider timeProvider,
        IBilibiliApiClient client)
    {
        _wbiKeyProvider = wbiKeyProvider ?? throw new ArgumentNullException(nameof(wbiKeyProvider));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public Task<PlayUrl?> ResolveAsync(
        DownloadExecutionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var downloading = context.Downloading;
        var requirements = new PlaybackRequirements(
            downloading.DownloadBase.Resolution.Id > 0
                ? downloading.DownloadBase.Resolution.Id
                : VideoPagePlaybackMapper.GetPreferredVideoQuality(context.Settings),
            context.NeedsAudio,
            context.NeedsVideo,
            PlaybackQualityCatalog.GetCodecIds().FirstOrDefault(codec =>
                codec.Name == downloading.DownloadBase.VideoCodecName)?.Id ?? 0,
            downloading.DownloadBase.AudioCodec.Id);
        var streamType = downloading.Downloading.PlayStreamType == PlayStreamType.Bangumi
                         && downloading.DownloadBase.EpisodeId <= 0
            ? PlayStreamType.Video
            : downloading.Downloading.PlayStreamType;
        return streamType switch
        {
            PlayStreamType.Video => WbiRequestExecutor.ExecuteAsync(
                _wbiKeyProvider,
                (keys, unixTimeSeconds) => _client.GetVideoPlayUrlWithFallbackAsync(
                    keys,
                    unixTimeSeconds,
                    downloading.DownloadBase.Avid,
                    downloading.DownloadBase.Bvid,
                    downloading.DownloadBase.Cid,
                    downloading.DownloadBase.Page,
                    requirements,
                    preferWebPage: true,
                    cancellationToken),
                _timeProvider,
                cancellationToken),
            PlayStreamType.Bangumi => _client.GetBangumiPlayUrlWithFallbackAsync(
                downloading.DownloadBase.Avid,
                downloading.DownloadBase.Bvid,
                downloading.DownloadBase.Cid,
                downloading.DownloadBase.EpisodeId,
                requirements,
                preferWebPage: true,
                cancellationToken),
            PlayStreamType.Cheese => _client.GetCheesePlayUrlAsync(
                downloading.DownloadBase.Avid,
                downloading.DownloadBase.Bvid,
                downloading.DownloadBase.Cid,
                downloading.DownloadBase.EpisodeId,
                cancellationToken: cancellationToken),
            _ => Task.FromResult<PlayUrl?>(null)
        };
    }
}
