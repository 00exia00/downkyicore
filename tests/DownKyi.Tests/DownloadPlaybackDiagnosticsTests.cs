using DownKyi.Core.BiliApi;
using DownKyi.Core.BiliApi.VideoStream.Models;
using DownKyi.Presentation;
using DownKyi.Services;
using DownKyi.Services.Download;
using Microsoft.Extensions.Logging;

namespace DownKyi.Tests;

public sealed class DownloadPlaybackDiagnosticsTests
{
    [Theory]
    [InlineData("GetVideoPlayUrlAsync", "GetVideoPlayUrlAsync")]
    [InlineData("https://private.invalid/path?token=secret", "unknown")]
    public async Task PlaybackFailureRecordsSafeOperationAndApiCode(string operation, string safeOperation)
    {
        using var settings = new TestSettingsStore();
        var logger = new RecordingLogger();
        var service = new FailingInfo(new BilibiliApiResponseException(operation,
            "Cookie:secret; https://private.invalid/media?token=secret", new FormatException("private-detail"), -504));
        var page = new VideoPage { Bvid = "private-video", Cid = 42 };
        await DownloadPlaybackPreparation.PrepareAsync(service, page, settings.Store.Current,
            DownloadContentSelection.All, logger, TestContext.Current.CancellationToken);
        var message = Assert.Single(logger.Messages);
        Assert.Contains($"operation={safeOperation}", message, StringComparison.Ordinal);
        Assert.Contains("apiCode=-504", message, StringComparison.Ordinal);
        Assert.Contains("innerType=FormatException", message, StringComparison.Ordinal);
        Assert.DoesNotContain("private", message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
        Assert.Null(page.PlayUrl);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlaybackTransportTimeoutSkipsItemWhileCallerCancellationPropagates(bool callerCanceled)
    {
        using var settings = new TestSettingsStore();
        using var cancellation = new CancellationTokenSource();
        if (callerCanceled) await cancellation.CancelAsync();
        var logger = new RecordingLogger();
        var service = new FailingInfo(new TaskCanceledException("fixture", new TimeoutException("ConnectTimeout")));
        var page = new VideoPage();
        var prepare = DownloadPlaybackPreparation.PrepareAsync(service, page, settings.Store.Current,
            DownloadContentSelection.All, logger, cancellation.Token);
        if (callerCanceled)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => prepare);
            Assert.Empty(logger.Messages);
        }
        else
        {
            await prepare.ConfigureAwait(true);
            Assert.Contains("reason=Timeout", Assert.Single(logger.Messages), StringComparison.Ordinal);
            Assert.Null(page.PlayUrl);
        }
    }

    private sealed class FailingInfo(Exception failure) : IInfoService
    {
        public VideoInfoView? GetVideoView(CancellationToken cancellationToken = default) => null;
        public IList<VideoSection>? GetVideoSections(bool noUgc, CancellationToken cancellationToken = default) => null;
        public IList<VideoPage>? GetVideoPages(CancellationToken cancellationToken = default) => null;
        public Task<PlayUrl?> GetVideoStreamAsync(VideoPage page, CancellationToken cancellationToken = default) =>
            Task.FromException<PlayUrl?>(failure);
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
