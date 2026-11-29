using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using DownKyi.Application.Diagnostics;
using DownKyi.Core.BiliApi;
using DownKyi.Core.Settings;
using DownKyi.Presentation;
using DownKyi.Services.Video;
using Microsoft.Extensions.Logging;

namespace DownKyi.Services.Download;

internal static class DownloadPlaybackPreparation
{
    private static readonly TimeSpan ItemTimeout = TimeSpan.FromSeconds(45);

    public static async Task PrepareAsync(
        IInfoService service,
        VideoPage page,
        ApplicationSettings settings,
        DownloadContentSelection content,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        preparation.CancelAfter(ItemTimeout);
        page.PlayUrl = null;
        page.VideoQuality = new VideoQuality();
        page.AudioQualityFormat = string.Empty;
        try
        {
            var requirements = VideoPagePlaybackMapper.GetRequirements(settings) with { Audio = content.Audio, Video = content.Video };
            var playUrl = await service.GetVideoStreamAsync(page, requirements, preparation.Token).ConfigureAwait(false);
            VideoPagePlaybackMapper.ApplyPlayUrl(playUrl, page, settings);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogFailure(logger, page, exception, "Timeout");
        }
        catch (Exception exception) when (IsUnavailableItem(exception))
        {
            var reason = exception is BilibiliApiResponseException api ? api.FailureKind.ToString() : exception.GetType().Name;
            LogFailure(logger, page, exception, reason);
        }
    }

    private static void LogFailure(ILogger logger, VideoPage page, Exception exception, string reason)
    {
        var api = exception as BilibiliApiResponseException;
        var operation = api?.Operation;
        var safeOperation = !string.IsNullOrEmpty(operation) && operation.Length <= 96
                            && operation.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
            ? operation : "unknown";
        var apiCode = api?.Code?.ToString(CultureInfo.InvariantCulture) ?? "none";
        var httpStatus = exception is HttpRequestException { StatusCode: { } status }
            ? ((int)status).ToString(CultureInfo.InvariantCulture) : "none";
        var mediaId = DownloadDiagnosticLogger.GetSafeId(
            FormattableString.Invariant($"{page.Bvid}:{page.Cid}:{page.Page}"));
        logger.LogWarningMessage(
            $"Download item preparation failed; reason={reason}; operation={safeOperation}; " +
            $"apiCode={apiCode}; httpStatus={httpStatus}; media={mediaId}; " +
            $"exceptionType={exception.GetType().Name}; innerType={exception.InnerException?.GetType().Name ?? "none"}.");
    }

    public static bool CanDownload(VideoPage page, DownloadContentSelection content)
    {
        if (!content.Audio && !content.Video)
        {
            return true;
        }

        if (page.PlayUrl == null)
        {
            return false;
        }

        var kind = DownloadMediaStage.DetectMediaKind(page.PlayUrl);
        return kind == DownloadMediaKind.Durl
            ? content.Video && page.VideoQuality.Quality > 0
            : (!content.Video || page.VideoQuality.Quality > 0)
              && (!content.Audio || !string.IsNullOrEmpty(page.AudioQualityFormat));
    }

    public static bool IsUnavailableItem(Exception exception) =>
        exception is BilibiliApiResponseException or HttpRequestException
            or IOException or TimeoutException or Newtonsoft.Json.JsonException;
}
