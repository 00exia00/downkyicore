using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Platform;
using DownKyi.Application.Desktop;
using DownKyi.Core.BiliApi.Users.Models;
using DownKyi.Core.Settings;
using DownKyi.CustomControl.AsyncImageLoader;
using DownKyi.CustomControl.AsyncImageLoader.Loaders;
using DownKyi.Platform;
using DownKyi.Services.UserSpace;
using DownKyi.ViewModels;
using DownKyi.Views;
using Microsoft.Extensions.Logging.Abstractions;

namespace DownKyi.Desktop.Tests;

public sealed partial class UiSmokeTests
{
    [AvaloniaFact]
    public async Task PublicSpaceKeepsItsLocalBannerWhenTheNextUsersCoverFails()
    {
        DesktopTestResources.EnsureProductThemeResources();
        var directory = Directory.CreateTempSubdirectory("downkyi-banner-");
        using var handler = new BannerResponseHandler();
        using var client = new HttpClient(handler, false);
        using var loader = new BaseWebImageLoader(client, false);
        var previousLoader = ImageLoader.AsyncImageLoader;
        var window = new Window { Width = 840, Height = 620 };
        try
        {
            ImageLoader.AsyncImageLoader = loader;
            using var settings = new SettingsStore(Path.Combine(directory.FullName, "settings.json"));
            ViewUserSpaceViewModel? model = null;
            using var navigation = new AvaloniaNavigationService(
                route => route == AppRoute.UserSpace ? model! : new NavigationProbe(route), static action => action());
            model = new ViewUserSpaceViewModel(new DesktopInteractionContextStub(navigation), settings,
                new BannerProfileCoordinator(), NullLogger<ViewUserSpaceViewModel>.Instance);
            var view = new ViewUserSpace { DataContext = model };
            window.Content = view;
            window.Show();
            var banner = Assert.IsType<Grid>(view.FindControl<Grid>("SpaceBanner"));
            var local = Assert.IsType<Image>(banner.Children[0]);
            var remote = Assert.IsType<Image>(banner.Children[1]);

            navigation.Navigate(new AppNavigationRequest(AppRoute.UserSpace, Parameter: 1L));
            await WaitForBannerImageAsync(remote).ConfigureAwait(true);
            Assert.NotNull(remote.Source);

            navigation.Navigate(new AppNavigationRequest(AppRoute.UserSpace, Parameter: 2L));
            var token = await handler.SlowRequest.Task
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken).ConfigureAwait(true);
            Assert.Null(remote.Source);
            navigation.Navigate(new AppNavigationRequest(AppRoute.UserSpace, Parameter: 3L));
            await WaitForBannerImageAsync(remote).ConfigureAwait(true);
            Assert.True(token.IsCancellationRequested);
            handler.ReleaseSlowRequest.SetResult();
            await handler.SlowResponse.Task
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken).ConfigureAwait(true);
            window.UpdateLayout();

            Assert.True(handler.MissingImageRequested);
            Assert.Null(remote.Source);
            Assert.NotNull(local.Source);
            Assert.True(local.IsEffectivelyVisible);
            Assert.True(local.Bounds.Width > 0 && local.Bounds.Height > 0);
        }
        finally
        {
            handler.ReleaseSlowRequest.TrySetResult();
            window.Close();
            ImageLoader.AsyncImageLoader = previousLoader;
            directory.Delete(true);
        }
    }

    private static async Task WaitForBannerImageAsync(Image image)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == ImageLoader.IsLoadingProperty && !ImageLoader.GetIsLoading(image))
                complete.TrySetResult();
        }
        image.PropertyChanged += OnChanged;
        try
        {
            if (ImageLoader.GetIsLoading(image))
                await complete.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken).ConfigureAwait(true);
        }
        finally
        {
            image.PropertyChanged -= OnChanged;
        }
    }

    private sealed class BannerProfileCoordinator : IUserSpaceLoadCoordinator
    {
        public Task<UserSpaceSnapshot> LoadAsync(long mid, CancellationToken cancellationToken) =>
            Task.FromResult(new UserSpaceSnapshot($"https://fixture.invalid/{mid}",
                new UserInfoForSpace { Mid = mid, Level = 1 }, [], null, [], null, null));
    }

    private sealed class BannerResponseHandler : HttpMessageHandler
    {
        public TaskCompletionSource<CancellationToken> SlowRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSlowRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SlowResponse { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool MissingImageRequested { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            switch (request.RequestUri?.AbsolutePath)
            {
                case "/3":
                    MissingImageRequested = true;
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                case "/2":
                    SlowRequest.SetResult(cancellationToken);
                    await ReleaseSlowRequest.Task.ConfigureAwait(false);
                    SlowResponse.SetResult();
                    break;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(AssetLoader.Open(new Uri("avares://DownKyi.Desktop/Resources/checked.png")))
            };
        }
    }
}
