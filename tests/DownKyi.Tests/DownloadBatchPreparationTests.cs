using DownKyi.Application.Desktop;
using DownKyi.Application.Downloads;
using DownKyi.Core.BiliApi;
using DownKyi.Core.BiliApi.VideoStream;
using DownKyi.Core.BiliApi.VideoStream.Models;
using DownKyi.Core.Settings;
using DownKyi.Infrastructure.Downloads;
using DownKyi.Infrastructure.Time;
using DownKyi.Presentation;
using DownKyi.Services;
using DownKyi.Services.Download;
using DownKyi.Services.Video;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace DownKyi.Tests;

public sealed class DownloadBatchPreparationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "downkyi-batch", Guid.NewGuid().ToString("N"));
    private readonly TestSettingsStore _settings = new();
    private readonly SqliteDownloadTaskStore _store;
    private readonly DownloadTaskApplicationService _tasks;
    private readonly DownloadTaskProjectionStore _projections;
    private readonly DownloadTaskAdmissionService _admission;
    private readonly RecordingDownloadTaskQueue _queue = new();
    private readonly RecordingDialogs _dialogs = new();
    private readonly AddToDownloadService _service;

    public DownloadBatchPreparationTests()
    {
        Directory.CreateDirectory(_directory);
        _settings.Store.Update(current => current with
        {
            User = current.User with { Mid = 1, IsVip = true },
            Basic = current.Basic with { RepeatDownloadStrategy = RepeatDownloadStrategy.JumpOver },
            Video = current.Video with
            {
                Quality = 80,
                AudioQuality = 30280,
                IsUseSaveVideoRootPath = AllowStatus.Yes,
                SaveVideoRootPath = _directory,
                Content = current.Video.Content with
                {
                    DownloadAudio = true,
                    DownloadVideo = true,
                    DownloadDanmaku = false,
                    DownloadSubtitle = false,
                    DownloadCover = false,
                    GenerateMovieMetadata = false
                }
            }
        });
        var clock = new SystemClock();
        _store = new SqliteDownloadTaskStore(new SqliteDownloadTaskStoreOptions(Path.Combine(_directory, "download.db")), clock);
        _tasks = new DownloadTaskApplicationService(_store, clock);
        _projections = new DownloadTaskProjectionStore(_tasks, clock);
        _admission = new DownloadTaskAdmissionService(new DownloadListState(), _tasks, _projections, _queue);
        var client = new TestBilibiliApiClient();
        _service = new AddToDownloadService(PlayStreamType.Video, _admission,
            new DownloadDuplicatePolicy(_tasks, new Notifications(), _dialogs),
            new DownloadMovieMetadataBuilder(NullLogger<DownloadMovieMetadataBuilder>.Instance),
            _settings.Store, new VideoTagProvider(client), new TestWbiKeyProvider(), client, _dialogs,
            NullLogger<AddToDownloadService>.Instance);
    }

    [Fact]
    public async Task LowerQualityItemsAreQueuedAutomaticallyWithoutAConfirmation()
    {
        _dialogs.OnShow = () => Assert.Fail("Lower quality must not open a confirmation dialog.");
        await _service.SetDirectory(TestContext.Current.CancellationToken);

        var count = await _service.AddBatchAsync(
            [new Info("lower-a", 1, 64), new Info("exact", 2, 80), new Info("lower-b", 3, 32)],
            _directory, TestContext.Current.CancellationToken);

        Assert.Equal(3, count);
        Assert.Empty(_dialogs.Requests);
        Assert.Equal(3, _queue.Enqueued.Count);
        var tasks = await _tasks.GetUnfinishedAsync(TestContext.Current.CancellationToken);
        Assert.Equal([32, 64, 80], tasks.Select(task => task.Metadata.Resolution.Id).Order().ToArray());
    }

    [Theory]
    [InlineData(true, 16, 64, 32, 64)]
    [InlineData(true, 32, 16, 64, 64)]
    [InlineData(false, 64, 32, 16, 64)]
    [InlineData(false, 16, 32, 64, 64)]
    [InlineData(true, 120, 64, 80, 80)]
    [InlineData(false, 80, 120, 64, 80)]
    public async Task DetailAndBatchChooseHighestLowerQualityButKeepRequestedQualityWhenAvailable(
        bool batch, int first, int second, int third, int expected)
    {
        await _service.SetDirectory(TestContext.Current.CancellationToken);
        var info = new Info("available-qualities", 40, first) { AdditionalQualities = [second, third] };
        int count;
        if (batch)
        {
            count = await _service.AddBatchAsync([info], _directory, TestContext.Current.CancellationToken);
        }
        else
        {
            _service.SetVideoInfoService(info);
            _service.GetVideo();
            count = await _service.AddToDownload(_directory, isAll: false, TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, count);
        Assert.Empty(_dialogs.Requests);
        var task = Assert.Single(await _tasks.GetUnfinishedAsync(TestContext.Current.CancellationToken));
        Assert.Equal(expected, task.Metadata.Resolution.Id);
    }

    [Fact]
    public async Task UnavailablePageDoesNotDiscardOtherPagesInTheSameCollection()
    {
        await _service.SetDirectory(TestContext.Current.CancellationToken);
        var info = new Info("collection", 10, 80, unavailableFirstPage: true);

        var count = await _service.AddBatchAsync([info], _directory, TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        Assert.Equal(2, info.StreamRequests);
        Assert.Empty(_dialogs.Requests);
        Assert.Single(_queue.Enqueued);
    }

    [Fact]
    public async Task SidecarOnlyDownloadDoesNotRequestPlaybackOrQualityConfirmation()
    {
        _settings.Store.Update(current => current with
        {
            Video = current.Video with
            {
                Content = current.Video.Content with { DownloadAudio = false, DownloadVideo = false, DownloadSubtitle = true }
            }
        });
        await _service.SetDirectory(TestContext.Current.CancellationToken);
        var info = new Info("subtitles", 20, 0);

        var count = await _service.AddBatchAsync([info], _directory, TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        Assert.Equal(0, info.StreamRequests);
        Assert.Empty(_dialogs.Requests);
        var task = Assert.Single(await _tasks.GetUnfinishedAsync(TestContext.Current.CancellationToken));
        Assert.True(task.Plan.RequestedAssets["downloadSubtitle"]);
        Assert.False(task.Plan.RequestedAssets["downloadVideo"]);
    }

    [Fact]
    public async Task CancellationDuringQualityDiscoveryDoesNotPersistAnyDraft()
    {
        using var cancellation = new CancellationTokenSource();
        var info = new Info("lower", 30, 32) { OnStream = cancellation.Cancel };
        await _service.SetDirectory(cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.AddBatchAsync(
            [info], _directory, cancellation.Token));

        Assert.Empty(_queue.Enqueued);
        Assert.Empty(await _tasks.GetUnfinishedAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PersistedAndWithinBatchDuplicatesAreSkippedBeforeAnyPlaybackRequest()
    {
        await _service.SetDirectory(TestContext.Current.CancellationToken);
        Assert.Equal(1, await _service.AddBatchAsync([new Info("existing", 50, 80)],
            _directory, TestContext.Current.CancellationToken));
        var existingWithDifferentQuality = new Info("existing-new-quality", 50, 32);
        var first = new Info("new", 51, 80);
        var repeated = new Info("same-new", 51, 64);

        var count = await _service.AddBatchAsync([existingWithDifferentQuality, first, repeated],
            _directory, TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        Assert.Equal(0, existingWithDifferentQuality.StreamRequests);
        Assert.Equal(0, repeated.StreamRequests);
        Assert.Equal(1, first.StreamRequests);
        Assert.Empty(_dialogs.Requests);
    }

    [Theory]
    [InlineData(AppDialogOutcome.Accepted, 2)]
    [InlineData(AppDialogOutcome.Rejected, 0)]
    public async Task CompletedBatchIsReviewedOnceBeforePlayback(AppDialogOutcome outcome, int expected)
    {
        await _service.SetDirectory(TestContext.Current.CancellationToken);
        await _service.AddBatchAsync([new Info("old-a", 61, 80), new Info("old-b", 62, 80)],
            _directory, TestContext.Current.CancellationToken);
        foreach (var task in await _tasks.GetUnfinishedAsync(TestContext.Current.CancellationToken))
        {
            await _tasks.StartAsync(task.Id, TestContext.Current.CancellationToken);
            await _tasks.CompleteAsync(task.Id, new DownKyi.Domain.Downloads.DownloadCompletion(
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "fixture", null), TestContext.Current.CancellationToken);
        }
        _settings.Store.Update(current => current with
        {
            Basic = current.Basic with { RepeatDownloadStrategy = RepeatDownloadStrategy.Ask }
        });
        var first = new Info("repeat-a", 61, 80);
        var second = new Info("repeat-b", 62, 80);
        _dialogs.Outcome = outcome;
        _dialogs.OnShow = () =>
        {
            Assert.Equal(0, first.StreamRequests);
            Assert.Equal(0, second.StreamRequests);
        };

        var count = await _service.AddBatchAsync([first, second], _directory, TestContext.Current.CancellationToken);

        Assert.Equal(expected, count);
        Assert.Single(_dialogs.Requests);
        Assert.Equal(expected, first.StreamRequests + second.StreamRequests);
    }

    public void Dispose()
    {
        _admission.Dispose();
        _projections.Dispose();
        _tasks.Dispose();
        _store.Dispose();
        _settings.Dispose();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_directory, "download.db"),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 5
        }.ToString());
        SqliteConnection.ClearPool(connection);
        Directory.Delete(_directory, recursive: true);
    }

    private sealed class RecordingDialogs : IAppDialogService
    {
        public AppDialogOutcome Outcome { get; set; } = AppDialogOutcome.Accepted;
        public Action? OnShow { get; set; }
        public List<AppDialogRequest> Requests { get; } = [];

        public Task<AppDialogResult> ShowAsync(AppDialogRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            OnShow?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AppDialogResult(Outcome, new Dictionary<string, object?>()));
        }
    }

    private sealed class Notifications : IUserNotificationService
    {
        public event EventHandler<UserNotificationEventArgs>? NotificationRaised { add { } remove { } }
        public void Show(string message) { }
    }

    private sealed class Info(string name, long cid, int quality, bool unavailableFirstPage = false) : IInfoService
    {
        public int[] AdditionalQualities { get; init; } = [];
        public Action? OnStream { get; init; }
        public int StreamRequests { get; private set; }
        public VideoInfoView GetVideoView(CancellationToken cancellationToken = default) => new() { Title = name };
        public IList<VideoSection>? GetVideoSections(bool noUgc, CancellationToken cancellationToken = default) => null;
        public IList<VideoPage> GetVideoPages(CancellationToken cancellationToken = default) => unavailableFirstPage
            ? [CreatePage(0), CreatePage(1)] : [CreatePage(0)];

        public Task<PlayUrl?> GetVideoStreamAsync(VideoPage page, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StreamRequests++;
            OnStream?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (unavailableFirstPage && page.Cid == cid)
            {
                throw new BilibiliApiResponseException("fixture", "Unavailable.", code: -404);
            }

            return Task.FromResult<PlayUrl?>(new PlayUrl
            {
                Dash = new PlayUrlDash
                {
                    Video = new[] { quality }.Concat(AdditionalQualities).Select(id => new PlayUrlDashVideo
                    { Id = id, CodecId = 7, BaseAddress = "https://media.invalid/video" }).ToArray(),
                    Audio = [new PlayUrlDashVideo { Id = 30280, BaseAddress = "https://media.invalid/audio" }]
                }
            });
        }

        private VideoPage CreatePage(int part) => new()
        {
            Name = part == 0 ? name : name + "-part",
            Cid = cid + part,
            Avid = cid,
            Bvid = "BV-fixture",
            EpisodeId = -1,
            Order = part + 1,
            Page = part + 1,
            IsSelected = true
        };
    }
}
