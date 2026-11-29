using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using DownKyi.Application.Desktop;
using DownKyi.Application.Diagnostics;
using DownKyi.Commands;
using DownKyi.Core.BiliApi;
using DownKyi.Presentation;

namespace DownKyi.ViewModels;

internal partial class ViewPublicationViewModel
{
    private long _dynamicMid = -1;
    private string? _dynamicOffset;
    private readonly HashSet<string> _dynamicOffsets = new(StringComparer.Ordinal);
    private bool _isDynamicMode;
    private bool _hasMoreDynamics;
    private DownKyiAsyncDelegateCommand? _loadMoreDynamicsCommand;

    public bool IsDynamicMode => _isDynamicMode;
    public bool HasMoreDynamics
    {
        get => _hasMoreDynamics;
        private set
        {
            SetProperty(ref _hasMoreDynamics, value);
            LoadMoreDynamicsCommand.NotifyCanExecuteChanged();
        }
    }

    public DownKyiAsyncDelegateCommand LoadMoreDynamicsCommand =>
        _loadMoreDynamicsCommand ??= new DownKyiAsyncDelegateCommand(
            LoadMoreDynamicsAsync, _logger,
            canExecute: () => !IsDisposed && IsDynamicMode && IsEnabled && HasMoreDynamics);

    private void SetDynamicMode(bool value)
    {
        SetProperty(ref _isDynamicMode, value, nameof(IsDynamicMode));
        SearchCommand.NotifyCanExecuteChanged();
    }

    private void NavigateToDynamics(DynamicVideoNavigationPayload payload)
    {
        if (!IsDynamicMode || _dynamicMid != payload.Mid)
        {
            CancelLoadOperations();
            InitView();
            _loadedPayload = null;
            _dynamicMid = payload.Mid;
            _mid = payload.Mid;
            _dynamicOffset = null;
            _dynamicOffsets.Clear();
            SetDynamicMode(true);
            HasMoreDynamics = true;
            TabHeaders.Add(new TabHeader { Id = 0, Title = "动态中的影片" });
            _suppressTabSelection = true;
            SelectTabId = 0;
            _suppressTabSelection = false;
        }

        if (!_hasLoadedPage)
        {
            RunFireAndForget(LoadMoreDynamicsAsync(), nameof(LoadMoreDynamicsAsync), _logger);
        }
    }

    private async Task LoadMoreDynamicsAsync()
    {
        if (!IsDynamicMode || !HasMoreDynamics || !IsEnabled || IsDisposed)
        {
            return;
        }

        var cancellationToken = ReplaceCancellationSource(ref _loadCancellation);
        IsEnabled = false;
        LoadingVisibility = Medias.Count == 0;
        NoDataVisibility = false;
        LoadMoreDynamicsCommand.NotifyCanExecuteChanged();
        try
        {
            var page = await _userSpaceCoordinator.LoadDynamicVideoPageAsync(
                _dynamicMid, _dynamicOffset, cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            if (page.HasMore && (string.IsNullOrWhiteSpace(page.Offset)
                || string.Equals(page.Offset, _dynamicOffset, StringComparison.Ordinal)
                || _dynamicOffsets.Contains(page.Offset)))
            {
                HasMoreDynamics = false;
                throw new BilibiliApiResponseException(nameof(LoadMoreDynamicsAsync), "动态列表返回重复游标。");
            }

            var seen = Medias.Select(media => media.Bvid).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var additions = page.Medias.Where(media => seen.Add(media.Bvid)).ToArray();
            foreach (var media in additions)
            {
                media.IsSelected = IsSelectAll;
            }
            Medias.AddRange(additions);
            _dynamicOffset = page.Offset;
            if (!string.IsNullOrWhiteSpace(page.Offset)) _dynamicOffsets.Add(page.Offset);
            HasMoreDynamics = page.HasMore;
            _hasLoadedPage = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException
            or ArgumentException or FormatException or Newtonsoft.Json.JsonException)
        {
            _logger.LogWarningMessage("Dynamic video loading failed.", exception);
            Notifications.Show("动态视频加载失败，可重试加载或重新进入页面。");
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsEnabled = true;
                LoadingVisibility = false;
                NoDataVisibility = Medias.Count == 0;
                LoadMoreDynamicsCommand.NotifyCanExecuteChanged();
            }
        }
    }
}
