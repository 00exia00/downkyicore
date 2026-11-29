using DownKyi.Application.Bilibili;
using DownKyi.Core.BiliApi.Sign;
using DownKyi.Core.BiliApi.VideoStream.Models;

namespace DownKyi.Core.BiliApi.VideoStream;

public sealed record PlaybackRequirements(int Quality, bool Audio, bool Video, int VideoCodec = 0, int AudioQuality = 0);

public static partial class VideoStreamApi
{
    public static async Task<PlayUrl?> GetVideoPlayUrlWithFallbackAsync(
        this IBilibiliApiClient client,
        WbiKeys keys,
        long unixTimeSeconds,
        long avid,
        string bvid,
        long cid,
        int page,
        PlaybackRequirements requirements,
        bool preferWebPage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(requirements);
        return await ResolvePlaybackSourcesAsync(
            ReadAsync,
            requirements,
            preferWebPage,
            cancellationToken).ConfigureAwait(false);

        Task<PlayUrl?> ReadAsync(bool webPage) => webPage
            ? GetPlayUrlWebPageAsync(
                client,
                BuildVideoPlayPageUrl(avid, bvid, page > 0 ? page : 1),
                DefaultWebPageRequestTimeout,
                cancellationToken)
            : client.GetVideoPlayUrlAsync(
                keys,
                unixTimeSeconds,
                avid,
                bvid,
                cid,
                requirements.Quality > 0 ? requirements.Quality : 125,
                cancellationToken);
    }

    public static Task<PlayUrl?> GetBangumiPlayUrlWithFallbackAsync(
        this IBilibiliApiClient client,
        long avid,
        string bvid,
        long cid,
        long episodeId,
        PlaybackRequirements requirements,
        bool preferWebPage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeId);
        return ResolvePlaybackSourcesAsync(
            webPage => webPage
                ? GetPlayUrlWebPageAsync(
                    client,
                    $"https://www.bilibili.com/bangumi/play/ep{episodeId}",
                    DefaultWebPageRequestTimeout,
                    cancellationToken)
                : client.GetBangumiPlayUrlAsync(
                    avid,
                    bvid,
                    cid,
                    episodeId,
                    requirements.Quality > 0 ? requirements.Quality : 125,
                    cancellationToken),
            requirements,
            preferWebPage,
            cancellationToken);
    }

    private static async Task<PlayUrl?> ResolvePlaybackSourcesAsync(
        Func<bool, Task<PlayUrl?>> readAsync,
        PlaybackRequirements requirements,
        bool preferWebPage,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlayUrl? first = null;
        Exception? firstFailure = null;
        try
        {
            first = NormalizePlayback(await readAsync(preferWebPage).ConfigureAwait(false));
        }
        catch (Exception exception) when (CanUseAlternatePlaybackSource(exception))
        {
            firstFailure = exception;
        }

        if (Satisfies(first, requirements, requireQuality: true))
        {
            return first;
        }

        PlayUrl? second = null;
        Exception? secondFailure = null;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            second = NormalizePlayback(await readAsync(!preferWebPage).ConfigureAwait(false));
        }
        catch (Exception exception) when (CanUseAlternatePlaybackSource(exception))
        {
            secondFailure = exception;
        }

        var combined = CombineDash(first, second);
        if (Satisfies(combined, requirements, requireQuality: true))
        {
            return combined;
        }

        if (Satisfies(second, requirements, requireQuality: true))
        {
            return second;
        }

        // Include complementary DASH sources when choosing the highest usable quality.
        // A complete low-quality source must not hide better video from the other source.
        var bestAvailable = new[] { combined, first, second }
            .Where(payload => Satisfies(payload, requirements, requireQuality: false))
            .OrderByDescending(MaximumVideoQuality)
            .FirstOrDefault();
        if (bestAvailable != null)
        {
            return bestAvailable;
        }

        if (first == null && second == null && (firstFailure != null || secondFailure != null))
        {
            var failure = secondFailure ?? firstFailure!;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        throw new BilibiliApiResponseException(nameof(ResolvePlaybackSourcesAsync),
            "播放来源缺少所选的视频或音频内容。")
        { FailureKind = BilibiliFailureKind.MissingMedia };
    }

    private static bool CanUseAlternatePlaybackSource(Exception exception) =>
        exception is HttpRequestException or IOException
            or BilibiliApiResponseException { Code: not -352 and not -403 and not -101 };

    private static bool Satisfies(PlayUrl? payload, PlaybackRequirements requirements, bool requireQuality)
    {
        if (payload == null || payload.IsPreview == true)
        {
            return false;
        }

        var dash = payload.Dash;
        var videoMatches = !requirements.Video || dash.Video.Any(video =>
            !requireQuality || (requirements.Quality <= 0 || video.Id == requirements.Quality)
                && (requirements.VideoCodec <= 0 || video.CodecId == requirements.VideoCodec));
        var audioMatches = !requirements.Audio || AllAudio(dash).Any(audio =>
            !requireQuality || requirements.AudioQuality <= 0 || audio.Id == requirements.AudioQuality);
        if (videoMatches && audioMatches)
        {
            return true;
        }

        return requirements.Video && payload.Durl.Count > 0
            && (!requireQuality || (requirements.Quality <= 0 || payload.Quality == requirements.Quality)
                && (requirements.VideoCodec <= 0 || payload.VideoCodecid == requirements.VideoCodec)
                && (!requirements.Audio || requirements.AudioQuality <= 0));
    }

    private static int MaximumVideoQuality(PlayUrl? payload) =>
        payload?.Dash?.Video.Count > 0
            ? payload.Dash.Video.Max(static video => video.Id)
            : payload?.Durl.Count > 0 ? payload.Quality : 0;

    private static PlayUrl? CombineDash(PlayUrl? first, PlayUrl? second)
    {
        if (first?.Dash == null || second?.Dash == null)
        {
            return null;
        }

        return new PlayUrl
        {
            Quality = Math.Max(first.Quality, second.Quality),
            VideoCodecid = first.VideoCodecid,
            AcceptQuality = first.AcceptQuality.Concat(second.AcceptQuality).Distinct().ToArray(),
            AcceptDescription = first.AcceptDescription,
            SupportFormats = first.SupportFormats.Concat(second.SupportFormats)
                .DistinctBy(static format => format.Quality).ToArray(),
            Dash = new PlayUrlDash
            {
                Duration = Math.Max(first.Dash.Duration, second.Dash.Duration),
                Video = MergeTracks(first.Dash.Video.Concat(second.Dash.Video)),
                Audio = MergeTracks(first.Dash.Audio.Concat(second.Dash.Audio)),
                Dolby = new PlayUrlDashDolby
                {
                    Audio = MergeTracks((first.Dash.Dolby?.Audio ?? []).Concat(second.Dash.Dolby?.Audio ?? []))
                },
                Flac = new PlayUrlDashFlac
                {
                    Audio = FirstTrack(MergeTracks(new[] { first.Dash.Flac?.Audio, second.Dash.Flac?.Audio }
                        .OfType<PlayUrlDashVideo>()))
                }
            }
        };
    }

    private static IEnumerable<PlayUrlDashVideo> AllAudio(PlayUrlDash dash) =>
        dash.Audio.Concat(dash.Dolby?.Audio ?? []).Concat(
            dash.Flac?.Audio is { } flac && HasAddress(flac) ? [flac] : []);

    private static bool HasDashAudio(PlayUrlDash dash) => AllAudio(dash).Any(HasAddress);
}
