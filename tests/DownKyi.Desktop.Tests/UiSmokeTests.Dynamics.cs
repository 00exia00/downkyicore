using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DownKyi.Application.Desktop;
using DownKyi.Platform;
using DownKyi.Presentation;
using DownKyi.Services;
using DownKyi.Services.UserSpace;
using DownKyi.ViewModels;
using DownKyi.Views;
using Microsoft.Extensions.Logging.Abstractions;

namespace DownKyi.Desktop.Tests;

public sealed partial class UiSmokeTests
{
    [AvaloniaTheory]
    [InlineData(false, 12)]
    [InlineData(true, 12)]
    [InlineData(false, 1)]
    public Task LoadMoreDynamicsKeepsExistingCardsAndShowsTheFirstNewVideo(bool selectAll, int newCount) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            DesktopTestResources.EnsureProductThemeResources();
            ViewPublicationViewModel? viewModel = null;
            using var navigation = new AvaloniaNavigationService(
                _ => viewModel!, static action => action());
            const int firstPageSize = 13;
            var videos = Enumerable.Range(0, firstPageSize + newCount).Select(i =>
                new PublicationMedia(navigation, AppRoute.Publication) { Bvid = $"BV-{i}" }).ToArray();
            var pending = new TaskCompletionSource<DynamicVideoPageSnapshot>();
            var coordinator = new PublicationPageCoordinatorStub(navigation)
            {
                DynamicHandler = (_, offset, _) => offset switch
                {
                    null => Task.FromResult(new DynamicVideoPageSnapshot(videos[..firstPageSize], true, "next")),
                    "next" => pending.Task,
                    _ => Task.FromResult(new DynamicVideoPageSnapshot([videos[^1]], false, string.Empty))
                }
            };
            viewModel = new ViewPublicationViewModel(new DesktopInteractionContextStub(navigation),
                new ContentDownloadCoordinatorStub(), coordinator, NullLogger<ViewPublicationViewModel>.Instance);
            navigation.Navigate(new AppNavigationRequest(AppRoute.Publication, AppRoute.UserSpace,
                new DynamicVideoNavigationPayload(42)));
            var view = new ViewPublication { DataContext = viewModel };
            var window = new Window { Width = 800, Height = 600, Content = view };
            window.Styles.Add(new FluentTheme());
            try
            {
                window.Show();
                window.UpdateLayout();
                var list = Assert.IsType<ListBox>(view.FindControl<ListBox>("NameMedias"));
                var scroll = Assert.Single(list.GetVisualDescendants().OfType<ScrollViewer>());
                var existingCard = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
                if (selectAll)
                {
                    list.SelectAll();
                }
                else
                {
                    list.SelectedIndex = 0;
                }
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                var previousOffset = new Vector(0, 80);
                scroll.Offset = previousOffset;
                window.UpdateLayout();

                viewModel.LoadMoreDynamicsCommand.Execute(null);
                Assert.False(viewModel.LoadingVisibility);
                Assert.Equal(previousOffset, scroll.Offset);
                Assert.Equal(firstPageSize, list.ItemCount);

                // The response overlaps the previous page by one video.
                pending.SetResult(new DynamicVideoPageSnapshot(videos[(firstPageSize - 1)..], true, "last"));
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                window.UpdateLayout();
                Assert.Equal(videos.Length, list.ItemCount);
                Assert.Same(existingCard, list.ContainerFromIndex(0));
                Assert.True(existingCard.IsSelected);
                var firstNew = Assert.IsType<ListBoxItem>(list.ContainerFromItem(videos[firstPageSize]));
                Assert.Equal(selectAll, firstNew.IsSelected);
                var rowOffset = Math.Min(firstNew.Bounds.Y, scroll.Extent.Height - scroll.Viewport.Height);
                Assert.Equal(rowOffset, scroll.Offset.Y, precision: 0);

                scroll.Offset = previousOffset;
                viewModel.LoadMoreDynamicsCommand.Execute(null);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Equal(previousOffset, scroll.Offset);
                Assert.Same(existingCard, list.ContainerFromIndex(0));
            }
            finally
            {
                window.Close();
            }
        });

    [AvaloniaFact]
    public Task DynamicsAppendDeduplicatePreserveSelectionAndStopCursorCycles() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            DesktopTestResources.EnsureProductThemeResources();
            ViewPublicationViewModel? viewModel = null;
            using var navigation = new AvaloniaNavigationService(
                route => route == AppRoute.Publication ? viewModel! : new NavigationProbe(route),
                static action => action());
            var calls = 0;
            PublicationMedia Media(string bvid) => new(navigation, AppRoute.Publication) { Bvid = bvid };
            var coordinator = new PublicationPageCoordinatorStub(navigation)
            {
                DynamicHandler = (_, offset, _) =>
                {
                    calls++;
                    return Task.FromResult(offset switch
                    {
                        null => new DynamicVideoPageSnapshot([Media("BV-a")], true, "a"),
                        "a" => new DynamicVideoPageSnapshot([], true, "b"),
                        "b" => new DynamicVideoPageSnapshot([Media("bv-A"), Media("BV-b")], true, "c"),
                        _ => new DynamicVideoPageSnapshot([Media("BV-cycle")], true, "a")
                    });
                }
            };
            viewModel = new ViewPublicationViewModel(new DesktopInteractionContextStub(navigation),
                new ContentDownloadCoordinatorStub(), coordinator, NullLogger<ViewPublicationViewModel>.Instance);
            navigation.Navigate(new AppNavigationRequest(AppRoute.Publication, AppRoute.UserSpace,
                new DynamicVideoNavigationPayload(42)));
            var first = Assert.Single(viewModel.Medias);
            first.IsSelected = true;
            viewModel.LoadMoreDynamicsCommand.Execute(null);
            Assert.Single(viewModel.Medias);
            Assert.True(viewModel.HasMoreDynamics);
            viewModel.LoadMoreDynamicsCommand.Execute(null);
            Assert.Equal(2, viewModel.Medias.Count);
            Assert.Same(first, viewModel.Medias[0]);
            Assert.True(first.IsSelected);
            navigation.Navigate(new AppNavigationRequest(AppRoute.VideoDetail, AppRoute.Publication, "fixture"));
            navigation.GoBack(AppNavigationRegion.Main);
            Assert.Equal(3, calls);
            Assert.Same(first, viewModel.Medias[0]);
            viewModel.LoadMoreDynamicsCommand.Execute(null);
            Assert.False(viewModel.HasMoreDynamics);
            Assert.False(viewModel.LoadMoreDynamicsCommand.CanExecute(null));
            Assert.Equal(2, viewModel.Medias.Count);
        });

    [AvaloniaFact]
    public Task DynamicsCanceledRequestCannotOverwritePageAfterNavigation() =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            DesktopTestResources.EnsureProductThemeResources();
            ViewPublicationViewModel? viewModel = null;
            using var navigation = new AvaloniaNavigationService(
                route => route == AppRoute.Publication ? viewModel! : new NavigationProbe(route),
                static action => action());
            var pending = new TaskCompletionSource<DynamicVideoPageSnapshot>();
            CancellationToken captured = default;
            var calls = 0;
            var coordinator = new PublicationPageCoordinatorStub(navigation)
            {
                DynamicHandler = (_, _, token) =>
                {
                    if (++calls == 1)
                    {
                        captured = token;
                        return pending.Task;
                    }
                    return Task.FromResult(new DynamicVideoPageSnapshot(
                        [new PublicationMedia(navigation, AppRoute.Publication) { Bvid = "BV-current" }], false, ""));
                }
            };
            viewModel = new ViewPublicationViewModel(new DesktopInteractionContextStub(navigation),
                new ContentDownloadCoordinatorStub(), coordinator, NullLogger<ViewPublicationViewModel>.Instance);
            navigation.Navigate(new AppNavigationRequest(AppRoute.Publication, AppRoute.UserSpace,
                new DynamicVideoNavigationPayload(42)));
            navigation.Navigate(new AppNavigationRequest(AppRoute.VideoDetail, AppRoute.Publication, "fixture"));
            Assert.True(captured.IsCancellationRequested);
            navigation.GoBack(AppNavigationRegion.Main);
            pending.SetResult(new DynamicVideoPageSnapshot(
                [new PublicationMedia(navigation, AppRoute.Publication) { Bvid = "BV-stale" }], true, "old"));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal("BV-current", Assert.Single(viewModel.Medias).Bvid);
            Assert.False(viewModel.HasMoreDynamics);
            Assert.True(viewModel.IsEnabled);
        });
}
