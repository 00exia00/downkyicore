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

internal sealed partial class AddToDownloadService
{
    private sealed record SelectedDownloadPage(
        IInfoService Service, VideoInfoView Video, VideoSection Section, int SectionCount, VideoPage Page);

    private SelectedDownloadPage[] SnapshotSelection(bool isAll) =>
        _videoSections == null || _videoInfoView == null || !HasRequestedContent()
            ? []
            : _videoSections.SelectMany(section => section.VideoPages
                .Where(page => isAll || page.IsSelected)
                .Select(page => new SelectedDownloadPage(
                    _videoInfoService, _videoInfoView, section, _videoSections.Count, page))).ToArray();

    private async Task<IReadOnlyList<PreparedDownloadPage>> PrepareSelectionAsync(
        IReadOnlyList<SelectedDownloadPage> selected,
        string directory,
        CancellationToken cancellationToken)
    {
        var prepared = new List<PreparedDownloadPage>();
        var settings = _settingsStore.Current;
        var resolved = new List<SelectedDownloadPage>();
        foreach (var item in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (item.Page.Cid <= 0)
                {
                    using var identityCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    identityCancellation.CancelAfter(TimeSpan.FromSeconds(45));
                    try
                    {
                        await item.Service.ResolvePageIdentityAsync(item.Page, identityCancellation.Token).ConfigureAwait(true);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogWarningMessage("Download identity resolution timed out.");
                        continue;
                    }
                }
                resolved.Add(item);
            }
            catch (Exception exception) when (DownloadPlaybackPreparation.IsUnavailableItem(exception))
            {
                _logger.LogWarningMessage($"Download identity resolution failed; error={exception.GetType().Name}.");
            }
        }

        var allowed = await _duplicatePolicy.ReviewBatchAsync(
            resolved.Select(item => item.Page).ToArray(), _downloadContent,
            settings.Basic.RepeatDownloadStrategy, cancellationToken).ConfigureAwait(true);
        foreach (var item in resolved)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = item.Page;
            if (!allowed.Remove(page))
            {
                continue;
            }

            if ((_downloadContent.Audio || _downloadContent.Video)
                && (page.PlayUrl == null || page.VideoQuality.Quality <= 0))
            {
                await DownloadPlaybackPreparation.PrepareAsync(
                    item.Service, page, settings, _downloadContent, _logger, cancellationToken).ConfigureAwait(true);
            }

            if (!DownloadPlaybackPreparation.CanDownload(page, _downloadContent))
            {
                continue;
            }

            var videoQuality = page.VideoQuality;
            var downloadingItem = DownloadTaskDraftFactory.Create(
                directory, item.Video, item.Section, item.SectionCount, page,
                videoQuality, settings, _downloadContent);
            try
            {
                if (settings.Video.Content.GenerateMovieMetadata && _downloadContent.Video)
                {
                    downloadingItem.Metadata = await _metadataBuilder
                        .BuildAsync(item.Video, page, cancellationToken).ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (DownloadPlaybackPreparation.IsUnavailableItem(exception))
            {
                _logger.LogWarningMessage($"Download metadata preparation failed; error={exception.GetType().Name}.");
                continue;
            }

            prepared.Add(new PreparedDownloadPage(
                downloadingItem,
                settings.Basic.RepeatFileAutoAddNumberSuffix));
        }

        return prepared;
    }
}
