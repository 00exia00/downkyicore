using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DownKyi.Application.Desktop;
using DownKyi.Platform;
using DownKyi.Presentation;
using DownKyi.ViewModels;
using DownKyi.Views;
using Microsoft.Extensions.Logging.Abstractions;

namespace DownKyi.Desktop.Tests;

public sealed partial class UiSmokeTests
{
    [AvaloniaTheory]
    [InlineData(1, false)]
    [InlineData(56, true)]
    public Task PartCountAndTotalDurationFitOnThePublicationCard(int partCount, bool countVisible) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        DesktopTestResources.EnsureProductThemeResources();
        using var navigation = new AvaloniaNavigationService(route => new NavigationProbe(route), static action => action());
        using var viewModel = new ViewPublicationViewModel(new DesktopInteractionContextStub(navigation),
            new ContentDownloadCoordinatorStub(), new PublicationPageCoordinatorStub(navigation),
            NullLogger<ViewPublicationViewModel>.Instance);
        viewModel.Medias.Add(new PublicationMedia(navigation, AppRoute.Publication)
        {
            Title = "多 P 视频示例",
            PartCount = partCount,
            Duration = "01:28:23"
        });
        var view = new ViewPublication { DataContext = viewModel };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();
            var blocks = view.GetVisualDescendants().OfType<TextBlock>().ToArray();
            var count = Assert.Single(blocks, block => block.Name == "namePartCount");
            var duration = Assert.Single(blocks, block => block.Name == "nameDuration");
            Assert.Equal($"共 {partCount} 个视频", count.Text);
            Assert.Equal("01:28:23", duration.Text);
            Assert.Equal(countVisible, count.IsEffectivelyVisible);
            Assert.True(duration.IsEffectivelyVisible);
            if (countVisible)
            {
                Assert.True(count.Bounds.Width > 0 && count.Bounds.Width < 150);
            }
            Assert.True(duration.Bounds.Width > 0 && duration.Bounds.Width < 150);
        }
        finally
        {
            window.Close();
        }
    });
}
