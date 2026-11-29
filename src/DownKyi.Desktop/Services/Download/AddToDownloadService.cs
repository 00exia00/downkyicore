using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DownKyi.Application.Bilibili;
using DownKyi.Application.Desktop;
using DownKyi.Application.Diagnostics;
using DownKyi.Core.BiliApi.Sign;
using DownKyi.Core.BiliApi.VideoStream;
using DownKyi.Core.Settings;
using DownKyi.Presentation;
using DownKyi.Services.Video;
using DownKyi.Utils;
using Microsoft.Extensions.Logging;

namespace DownKyi.Services.Download;

/// <summary>
/// Owns one add-to-download session from media selection through queue admission.
/// </summary>
/// Draft ownership is centralized in DownloadTaskDraftFactory.Create.
internal sealed partial class AddToDownloadService : IAddToDownloadSession
{
    private readonly DownloadTaskAdmissionService _admission;
    private readonly DownloadDuplicatePolicy _duplicatePolicy;
    private readonly DownloadMovieMetadataBuilder _metadataBuilder;
    private readonly ISettingsStore _settingsStore;
    private readonly IAppDialogService _dialogService;
    private readonly ILogger<AddToDownloadService> _logger;
    private IInfoService _videoInfoService = null!;
    private VideoInfoView? _videoInfoView;
    private IList<VideoSection>? _videoSections;
    private DownloadContentSelection _downloadContent = DownloadContentSelection.All;

    public AddToDownloadService(
        PlayStreamType streamType,
        DownloadTaskAdmissionService admission,
        DownloadDuplicatePolicy duplicatePolicy,
        DownloadMovieMetadataBuilder metadataBuilder,
        ISettingsStore settingsStore,
        IVideoTagProvider tagProvider,
        IWbiKeyProvider wbiKeyProvider,
        IBilibiliApiClient client,
        IAppDialogService dialogService,
        ILogger<AddToDownloadService> logger)
    {
        _admission = admission ?? throw new ArgumentNullException(nameof(admission));
        _duplicatePolicy = duplicatePolicy ?? throw new ArgumentNullException(nameof(duplicatePolicy));
        _metadataBuilder = metadataBuilder ?? throw new ArgumentNullException(nameof(metadataBuilder));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(tagProvider);
        ArgumentNullException.ThrowIfNull(wbiKeyProvider);
        ArgumentNullException.ThrowIfNull(client);

        switch (streamType)
        {
            case PlayStreamType.Video:
                _videoInfoService = new VideoInfoService(
                    settingsStore,
                    tagProvider,
                    wbiKeyProvider,
                    client);
                break;
            case PlayStreamType.Bangumi:
                _videoInfoService = new BangumiInfoService(
                    settingsStore,
                    client,
                    new VideoInfoService(settingsStore, tagProvider, wbiKeyProvider, client));
                break;
            case PlayStreamType.Cheese:
                _videoInfoService = new CheeseInfoService(settingsStore, client);
                break;
        }
    }

    public void SetVideoInfoService(IInfoService videoInfoService)
    {
        _videoInfoService = videoInfoService ?? throw new ArgumentNullException(nameof(videoInfoService));
        _videoInfoView = null;
        _videoSections = null;
    }

    public void GetVideo(VideoInfoView videoInfoView, IList<VideoSection> videoSections)
    {
        _videoInfoView = videoInfoView;
        _videoSections = videoSections;
    }

    public void GetVideo()
    {
        _videoInfoView = _videoInfoService.GetVideoView();
        if (_videoInfoView == null)
        {
            _logger.LogDebugMessage("VideoInfoView is null.");
            return;
        }

        _videoSections = _videoInfoService.GetVideoSections(true);
        if (_videoSections == null)
        {
            _logger.LogDebugMessage("Video sections do not exist.");
            _videoSections =
            [
                new VideoSection
                {
                    Id = 0,
                    Title = "default",
                    IsSelected = true,
                    VideoPages = _videoInfoService.GetVideoPages() ?? new List<VideoPage>()
                }
            ];
        }

        foreach (var section in _videoSections)
        {
            foreach (var item in section.VideoPages)
            {
                item.IsSelected = true;
            }
        }
    }

    public async Task<string?> SetDirectory(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = string.Empty;
        var videoSettings = _settingsStore.Current.Video;
        if (videoSettings.IsUseSaveVideoRootPath == AllowStatus.Yes)
        {
            _downloadContent = DownloadContentSelection.From(videoSettings.Content);
            directory = videoSettings.SaveVideoRootPath;
        }
        else
        {
            var result = await _dialogService.ShowAsync(
                new AppDialogRequest(AppDialog.DownloadSettings),
                cancellationToken).ConfigureAwait(true);
            if (result.Outcome == AppDialogOutcome.Accepted)
            {
                directory = result.Parameters.TryGetValue("directory", out var directoryValue)
                    ? directoryValue as string ?? string.Empty
                    : string.Empty;
                _downloadContent = new DownloadContentSelection(
                    GetBoolean(result.Parameters, "downloadAudio"),
                    GetBoolean(result.Parameters, "downloadVideo"),
                    GetBoolean(result.Parameters, "downloadDanmaku"),
                    GetBoolean(result.Parameters, "downloadSubtitle"),
                    GetBoolean(result.Parameters, "downloadCover"));
            }
        }

        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        if (!Directory.Exists(Directory.GetDirectoryRoot(directory)))
        {
            var alert = new AlertService(_dialogService);
            await alert
                .ShowError(DictionaryResource.GetString("DriveNotFound"), cancellationToken)
                .ConfigureAwait(true);
            return null;
        }

        if (!Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return directory;
    }

    public async Task<int> AddToDownload(
        string? directory,
        bool isAll = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(directory) || _videoSections == null || _videoInfoView == null)
        {
            return -1;
        }

        var prepared = await PrepareSelectionAsync(SnapshotSelection(isAll), directory, cancellationToken)
            .ConfigureAwait(true);
        return await AdmitPreparedAsync(prepared, cancellationToken).ConfigureAwait(true);
    }

    public async Task<int> AddBatchAsync(
        IReadOnlyList<IInfoService> videoInfoServices,
        string directory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(videoInfoServices);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var selected = new List<SelectedDownloadPage>();
        foreach (var service in videoInfoServices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                SetVideoInfoService(service);
                GetVideo();
                selected.AddRange(SnapshotSelection(isAll: true));
            }
            catch (Exception exception) when (DownloadPlaybackPreparation.IsUnavailableItem(exception))
            {
                _logger.LogWarningMessage($"Download item could not be prepared; error={exception.GetType().Name}.");
            }
        }

        var prepared = await PrepareSelectionAsync(selected, directory, cancellationToken).ConfigureAwait(true);
        return await AdmitPreparedAsync(prepared, cancellationToken).ConfigureAwait(true);
    }

    private async Task<int> AdmitPreparedAsync(
        IReadOnlyList<PreparedDownloadPage> prepared,
        CancellationToken cancellationToken)
    {
        var addedCount = 0;
        foreach (var page in prepared)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await _admission.AdmitAsync(
                        page.Item,
                        page.AutoAddNumberSuffix,
                        cancellationToken).ConfigureAwait(true))
                {
                    addedCount++;
                }
                else
                {
                    _duplicatePolicy.NotifyActiveDuplicate(page.Item.DownloadBase.Name);
                }
            }
            catch (IOException exception)
            {
                _logger.LogWarningMessage($"Download output could not be admitted; error={exception.GetType().Name}.");
                _duplicatePolicy.NotifyOutputConflict(page.Item.DownloadBase.Name);
            }
        }

        return addedCount;
    }

    private bool HasRequestedContent() => _downloadContent.Audio || _downloadContent.Video
        || _downloadContent.Danmaku || _downloadContent.Subtitle || _downloadContent.Cover;

    private static bool GetBoolean(IReadOnlyDictionary<string, object?> parameters, string key)
    {
        return parameters.TryGetValue(key, out var value) && value is true;
    }
}
