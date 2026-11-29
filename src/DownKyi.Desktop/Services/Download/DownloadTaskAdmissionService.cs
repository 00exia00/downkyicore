using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DownKyi.Application.Downloads;
using DownKyi.Domain.Downloads;
using DownKyi.ViewModels.DownloadManager;

namespace DownKyi.Services.Download;

internal sealed class DownloadTaskAdmissionService : IDisposable
{
    private readonly DownloadListState _downloadLists;
    private readonly IDownloadTaskApplicationService _tasks;
    private readonly DownloadTaskProjectionStore _projections;
    private readonly IDownloadTaskQueue _taskQueue;
    private readonly SemaphoreSlim _admissionGate = new(1, 1);
    private bool _disposed;

    public DownloadTaskAdmissionService(
        DownloadListState downloadLists,
        IDownloadTaskApplicationService tasks,
        DownloadTaskProjectionStore projections,
        IDownloadTaskQueue taskQueue)
    {
        _downloadLists = downloadLists ?? throw new ArgumentNullException(nameof(downloadLists));
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _projections = projections ?? throw new ArgumentNullException(nameof(projections));
        _taskQueue = taskQueue ?? throw new ArgumentNullException(nameof(taskQueue));
    }

    public async Task<bool> AdmitAsync(
        DownloadingItem item,
        bool autoAddNumberSuffix,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _admissionGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            var duplicateQuery = DownloadDuplicateQueryFactory.Create(item);
            var existing = await _tasks.FindDuplicatesAsync(duplicateQuery, cancellationToken)
                .ConfigureAwait(true);
            if (existing.Active != null)
            {
                return false;
            }

            var requestedPath = item.DownloadBase.FilePath;
            while (true)
            {
                item.DownloadBase.FilePath = await DownloadOutputPathResolver.ResolveAdmissionCollisionAsync(
                    requestedPath,
                    autoAddNumberSuffix,
                    (candidate, token) => _tasks.IsOutputPathReservedAsync(
                        candidate,
                        DownloadOutputPathKey.UsesCaseInsensitiveComparison,
                        token),
                    cancellationToken).ConfigureAwait(true);

                var result = await _projections.TryAddDownloadingAsync(item, duplicateQuery, cancellationToken)
                    .ConfigureAwait(true);
                if (result == DownloadAdmissionResult.Duplicate)
                {
                    return false;
                }

                if (result == DownloadAdmissionResult.Added)
                {
                    break;
                }

                if (!autoAddNumberSuffix)
                {
                    throw new IOException("The selected output path was reserved by another download.");
                }
            }

            // Once persisted, admission must finish even if the originating UI operation is canceled.
            _downloadLists.AddDownloading(item);
            await _taskQueue.EnqueueAsync(
                new DownloadTaskId(item.DownloadBase.Id),
                CancellationToken.None).ConfigureAwait(true);
            return true;
        }
        finally
        {
            _admissionGate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _admissionGate.Dispose();
        _disposed = true;
        GC.SuppressFinalize(this);
    }
}
