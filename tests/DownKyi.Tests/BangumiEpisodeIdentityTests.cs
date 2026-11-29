using DownKyi.Application.Bilibili;
using DownKyi.Core.BiliApi.VideoStream;
using DownKyi.Core.Settings;
using DownKyi.Domain.Downloads;
using DownKyi.Models;
using DownKyi.Presentation;
using DownKyi.Services;
using DownKyi.Services.Download;
using DownKyi.Services.Video;
using DownKyi.ViewModels.DownloadManager;

namespace DownKyi.Tests;

public sealed class BangumiEpisodeIdentityTests
{
    [Theory]
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC", "BV17x411w7KC")]
    [InlineData("https://www.bilibili.com/video/BV1xx411c7mD", "BV1xx411c7mD")]
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC?p=2", "BV17x411w7KC")]
    public async Task OrdinaryVideoInsideBangumiSectionUsesVideoPlaybackAndKeepsTheSeriesCover(string link, string expectedBvid)
    {
        ArgumentNullException.ThrowIfNull(link);
        using var settings = new TestSettingsStore();
        settings.Store.Update(current => current with { Video = current.Video with { VideoParseType = 0 } });
        var requests = new List<Uri>();
        var season = Newtonsoft.Json.JsonConvert.SerializeObject(new
        {
            code = 0,
            result = new
            {
                season_id = 42,
                type = 1,
                title = "series",
                cover = "https://media.invalid/series.jpg",
                episodes = new[] { new { id = 3489, ep_id = 999, aid = 1, bvid = "BV17x411w7KC", cid = 2 } },
                section = new[] { new { id = 1, title = "extras", episodes = new[] { new { id = 900, ep_id = 901, link, aid = 1, cid = 2 } } } }
            }
        });
        var client = new TestBilibiliApiClient
        {
            GetStringAsyncHandler = (request, _) =>
            {
                var uri = new Uri(request.RequestAddress);
                requests.Add(uri);
                return Task.FromResult(uri.AbsolutePath switch
                {
                    "/pgc/view/web/season" => season,
                    "/x/web-interface/wbi/view" => Newtonsoft.Json.JsonConvert.SerializeObject(new
                    {
                        code = 0,
                        data = new { aid = 1, bvid = expectedBvid, pages = new[] { new { cid = 2, page = 1 }, new { cid = 3, page = 2 } } }
                    }),
                    _ => """{"code":0,"data":{"quality":125,"durl":[{"order":1,"url":"https://media.invalid/segment"}]}}"""
                });
            }
        };
        var ordinary = new VideoInfoService(settings.Store, new VideoTagProvider(client), new TestWbiKeyProvider(), client);
        var service = await BangumiInfoService.CreateAsync("ss42", settings.Store, client, ordinary, TestContext.Current.CancellationToken);
        Assert.Equal(3489, Assert.Single(service.GetVideoPages(TestContext.Current.CancellationToken)).EpisodeId);
        var sections = Assert.IsAssignableFrom<IList<VideoSection>>(service.GetVideoSections(false, TestContext.Current.CancellationToken));
        var page = Assert.Single(sections[1].VideoPages);

        var payload = await service.GetVideoStreamAsync(page, TestContext.Current.CancellationToken);

        Assert.Equal(-1, page.EpisodeId);
        Assert.Equal(expectedBvid, page.Bvid);
        Assert.Equal(link.EndsWith("p=2", StringComparison.Ordinal) ? 3 : 2, page.Cid);
        Assert.Equal("/x/player/wbi/playurl", requests[^1].AbsolutePath);
        Assert.DoesNotContain(requests, uri => uri.AbsolutePath.StartsWith("/pgc/player", StringComparison.Ordinal));
        page.PlayUrl = payload;
        var item = DownloadTaskDraftFactory.Create(Path.GetTempPath(), service.GetVideoView(TestContext.Current.CancellationToken)!, sections[1], sections.Count,
            page, new VideoQuality { Quality = 80, SelectedVideoCodec = "AVC" }, settings.Store.Current, DownloadContentSelection.All);
        Assert.Equal(PlayStreamType.Bangumi, item.Downloading.PlayStreamType);
        Assert.Equal("https://media.invalid/series.jpg", item.DownloadBase.CoverUrl);
    }

    private const long EpisodeId = 3489;
    private const string PlaybackResponse =
        "{\"code\":0,\"message\":\"success\",\"result\":{\"video_info\":{\"quality\":125,\"durl\":[{\"order\":1,\"url\":\"https://media.invalid/segment\"}]}}}";

    [Fact]
    public async Task InfoServicePassesPageEpisodeIdToPlaybackRequest()
    {
        using var settings = new TestSettingsStore();
        settings.Store.Update(current => current with
        {
            Video = current.Video with { VideoParseType = 0 }
        });
        BilibiliHttpRequest? capturedRequest = null;
        var client = CreateClient(request => capturedRequest = request);
        var service = new BangumiInfoService(settings.Store, client,
            new VideoInfoService(settings.Store, new VideoTagProvider(client), new TestWbiKeyProvider(), client));
        var page = new VideoPage
        {
            Avid = 1,
            Bvid = "BV1fixture",
            Cid = 2,
            EpisodeId = EpisodeId
        };

        await service.GetVideoStreamAsync(
            page,
            TestContext.Current.CancellationToken);

        AssertEpisodeId(capturedRequest);
    }

    [Fact]
    public async Task DownloadResolverPassesPersistedEpisodeIdToPlaybackRequest()
    {
        using var settings = new TestSettingsStore();
        settings.Store.Update(current => current with
        {
            Video = current.Video with { VideoParseType = 0 }
        });
        BilibiliHttpRequest? capturedRequest = null;
        var client = CreateClient(request => capturedRequest = request);
        var resolver = new DownloadPlaybackResolver(
            new TestWbiKeyProvider(),
            TimeProvider.System,
            client);
        var context = CreateBangumiContext(settings.Store.Current);

        await resolver.ResolveAsync(
            context,
            TestContext.Current.CancellationToken);

        AssertEpisodeId(capturedRequest);
    }

    private static TestBilibiliApiClient CreateClient(Action<BilibiliHttpRequest> observeRequest)
    {
        return new TestBilibiliApiClient
        {
            GetStringAsyncHandler = (request, _) =>
            {
                observeRequest(request);
                return Task.FromResult(PlaybackResponse);
            }
        };
    }

    private static DownloadExecutionContext CreateBangumiContext(ApplicationSettings settings)
    {
        var taskId = new DownloadTaskId("bangumi-episode-identity");
        var downloadBase = new DownloadBase
        {
            Id = taskId.Value,
            Avid = 1,
            Bvid = "BV1fixture",
            Cid = 2,
            EpisodeId = EpisodeId,
            FilePath = Path.Combine(Path.GetTempPath(), "downkyi-bangumi-episode-identity")
        };
        var downloading = new DownloadingItem
        {
            DownloadBase = downloadBase,
            Downloading = new Downloading
            {
                Id = taskId.Value,
                DownloadBase = downloadBase,
                DownloadStatus = DownloadStatus.Downloading,
                PlayStreamType = PlayStreamType.Bangumi
            }
        };

        return new DownloadExecutionContext(
            taskId,
            downloading,
            settings,
            static (_, cancellationToken) => cancellationToken.ThrowIfCancellationRequested());
    }

    private static void AssertEpisodeId(BilibiliHttpRequest? capturedRequest)
    {
        var request = Assert.IsType<BilibiliHttpRequest>(capturedRequest);
        var requestUri = new Uri(request.RequestAddress);
        Assert.Equal("/pgc/player/web/v2/playurl", requestUri.AbsolutePath);
        Assert.Contains($"ep_id={EpisodeId}", requestUri.Query, StringComparison.Ordinal);
    }
}
