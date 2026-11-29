using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DownKyi.Application.Desktop;
using DownKyi.Application.Downloads;
using DownKyi.Core.Settings;
using DownKyi.Domain.Downloads;
using DownKyi.Presentation;
using DownKyi.Utils;

namespace DownKyi.Services.Download;

internal sealed class DownloadDuplicatePolicy
{
    private readonly IDownloadTaskApplicationService _tasks;
    private readonly IUserNotificationService _notificationService;
    private readonly IAppDialogService _dialogService;

    public DownloadDuplicatePolicy(
        IDownloadTaskApplicationService tasks,
        IUserNotificationService notificationService,
        IAppDialogService dialogService)
    {
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
    }

    public async Task<bool> ShouldSkipAsync(
        VideoPage page,
        VideoQuality videoQuality,
        RepeatDownloadStrategy strategy,
        CancellationToken cancellationToken,
        DownloadContentSelection? content = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(videoQuality);
        cancellationToken.ThrowIfCancellationRequested();
        var duplicateQuery = DownloadDuplicateQueryFactory.Create(page, videoQuality, content);
        var matches = await _tasks
            .FindDuplicatesAsync(duplicateQuery, cancellationToken)
            .ConfigureAwait(true);
        if (matches.Active != null)
        {
            NotifyActiveDuplicate(page.Name);
            return true;
        }

        if (matches.LatestCompleted == null)
        {
            return false;
        }

        return strategy switch
        {
            RepeatDownloadStrategy.Ask => await ResolveAskAsync(
                    matches.LatestCompleted,
                    cancellationToken)
                .ConfigureAwait(true),
            RepeatDownloadStrategy.ReDownload => false,
            RepeatDownloadStrategy.JumpOver => true,
            _ => true
        };
    }

    public async Task<HashSet<VideoPage>> ReviewBatchAsync(
        IReadOnlyList<VideoPage> pages,
        DownloadContentSelection content,
        RepeatDownloadStrategy strategy,
        CancellationToken cancellationToken)
    {
        var allowed = new HashSet<VideoPage>();
        var completed = new List<VideoPage>();
        var seen = new List<DownloadDuplicateQuery>();
        var skipped = 0;
        foreach (var page in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = DownloadDuplicateQueryFactory.Create(page, page.VideoQuality, content);
            if (seen.Any(previous => previous.Matches(query.Media, 0, string.Empty,
                    new DownloadQuality(0, string.Empty), query.RequestedAssets)))
            {
                skipped++;
                continue;
            }

            seen.Add(query);
            var matches = await _tasks.FindDuplicatesAsync(query, cancellationToken).ConfigureAwait(true);
            if (matches.Active != null)
            {
                skipped++;
            }
            else if (matches.LatestCompleted != null && strategy != RepeatDownloadStrategy.ReDownload)
            {
                completed.Add(page);
            }
            else
            {
                allowed.Add(page);
            }
        }

        if (skipped > 0)
        {
            _notificationService.Show($"已跳过 {skipped} 个活动任务或批内重复项。");
        }

        if (completed.Count > 0 && strategy == RepeatDownloadStrategy.Ask)
        {
            var names = string.Join("\n", completed.Take(8).Select(page => page.Name));
            var result = await _dialogService.ShowAsync(new AppDialogRequest(
                AppDialog.AlreadyDownloaded, new Dictionary<string, object?>
                {
                    ["message"] = $"本批次有 {completed.Count} 项已经下载，是否重新下载？\n{names}"
                }), cancellationToken).ConfigureAwait(true);
            if (result.Outcome == AppDialogOutcome.Accepted)
            {
                allowed.UnionWith(completed);
            }
        }

        return allowed;
    }

    public void NotifyActiveDuplicate(string pageName)
    {
        _notificationService.Show(
            $"{pageName}{DictionaryResource.GetString("TipAlreadyToAddDownloading")}");
    }

    public void NotifyOutputConflict(string pageName)
    {
        _notificationService.Show($"{pageName}：输出文件已被占用，请更换目录或开启文件名自动编号。");
    }

    private async Task<bool> ResolveAskAsync(
        DownloadTask task,
        CancellationToken cancellationToken)
    {
        var result = await _dialogService.ShowAsync(
            new AppDialogRequest(
                AppDialog.AlreadyDownloaded,
                new Dictionary<string, object?>
                {
                    ["message"] = $"{task.Metadata.Name}已下载，是否重新下载"
                }),
            cancellationToken).ConfigureAwait(true);
        return result.Outcome != AppDialogOutcome.Accepted;
    }
}
