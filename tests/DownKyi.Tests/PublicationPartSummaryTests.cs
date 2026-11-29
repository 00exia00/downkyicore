using System.Collections.Concurrent;
using DownKyi.Core.BiliApi.Users.Models;
using DownKyi.Core.BiliApi.Video.Models;
using DownKyi.Services.UserSpace;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;

namespace DownKyi.Tests;

public sealed class PublicationPartSummaryTests
{
    [Theory]
    [InlineData(60, 70, "02:10")]
    [InlineData(3600, 70, "01:01:10")]
    [InlineData(86400, 70, "24:01:10")]
    public async Task CardsInTheSameSeasonUseTheirOwnPartsAndDurations(long first, long second, string expected)
    {
        using var settings = new TestSettingsStore();
        var requests = new ConcurrentBag<string>();
        var videos = new[] { Video("BV-first", 7), Video("BV-single", 7), Video("BV-other", 7), Video("BV-first", 7) };
        var client = new TestBilibiliApiClient
        {
            GetStringAsyncHandler = (request, _) =>
            {
                var uri = new Uri(request.RequestAddress);
                if (uri.AbsolutePath.EndsWith("/arc/search", StringComparison.Ordinal))
                {
                    return Task.FromResult(PublicationBody(videos));
                }
                Assert.Equal("/x/player/pagelist", uri.AbsolutePath);
                requests.Add(uri.Query);
                return Task.FromResult(uri.Query switch
                {
                    "?bvid=BV-first" => PartsBody(Part(1, first), Part(2, second)),
                    "?bvid=BV-single" => PartsBody(Part(1, 104)),
                    "?bvid=BV-other" => PartsBody(Part(1, 10), Part(2, 20), Part(3, 30)),
                    _ => throw new InvalidOperationException("Unexpected video identity.")
                });
            }
        };
        var snapshot = await LoadAsync(settings, client);
        Assert.Equal(4, snapshot.TotalCount);
        Assert.Equal(expected, snapshot.Medias[0].Duration);
        Assert.Equal(2, snapshot.Medias[0].PartCount);
        Assert.Equal("共 2 个视频", snapshot.Medias[0].PartCountText);
        Assert.True(snapshot.Medias[0].HasMultipleParts);
        Assert.Equal("01:44", snapshot.Medias[1].Duration);
        Assert.Equal(1, snapshot.Medias[1].PartCount);
        Assert.False(snapshot.Medias[1].HasMultipleParts);
        Assert.Equal("01:00", snapshot.Medias[2].Duration);
        Assert.Equal(3, snapshot.Medias[2].PartCount);
        Assert.Equal(expected, snapshot.Medias[3].Duration);
        Assert.Equal(3, requests.Count);
    }

    [Theory]
    [InlineData("BV-no-season", 0, "?bvid=BV-no-season")]
    [InlineData("", 123, "?aid=123")]
    public async Task MultipartVideoDoesNotRequireSeasonMembership(string bvid, long aid, string query)
    {
        using var settings = new TestSettingsStore();
        var video = Video(bvid, 0);
        video.Aid = aid;
        var client = new TestBilibiliApiClient
        {
            GetStringAsyncHandler = (request, _) =>
            {
                var uri = new Uri(request.RequestAddress);
                if (uri.AbsolutePath.EndsWith("/arc/search", StringComparison.Ordinal))
                {
                    return Task.FromResult(PublicationBody(video));
                }
                Assert.Equal("/x/player/pagelist", uri.AbsolutePath);
                Assert.Equal(query, uri.Query);
                return Task.FromResult(PartsBody(Part(1, 30), Part(2, 40)));
            }
        };
        var media = Assert.Single((await LoadAsync(settings, client)).Medias);
        Assert.True(media.HasMultipleParts);
        Assert.Equal(2, media.PartCount);
        Assert.Equal("01:10", media.Duration);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("duplicate-cid")]
    [InlineData("duplicate-page")]
    [InlineData("missing-page")]
    [InlineData("invalid-cid")]
    [InlineData("zero-duration")]
    [InlineData("overflow")]
    [InlineData("api-failure")]
    [InlineData("timeout")]
    public async Task InvalidPartsNeverShowACollectionOrPartialTotalAndDoNotBreakOtherCards(string failure)
    {
        using var settings = new TestSettingsStore();
        var client = new TestBilibiliApiClient
        {
            GetStringAsyncHandler = (request, _) =>
            {
                var uri = new Uri(request.RequestAddress);
                if (uri.AbsolutePath.EndsWith("/arc/search", StringComparison.Ordinal))
                {
                    return Task.FromResult(PublicationBody(Video("BV-invalid", 7), Video("BV-valid", 7)));
                }
                Assert.Equal("/x/player/pagelist", uri.AbsolutePath);
                if (uri.Query == "?bvid=BV-valid")
                {
                    return Task.FromResult(PartsBody(Part(1, 104)));
                }
                return failure switch
                {
                    "empty" => Task.FromResult(PartsBody()),
                    "null" => Task.FromResult("""{"code":0,"data":null}"""),
                    "duplicate-cid" => Task.FromResult(PartsBody(Part(1, 60), new VideoPage { Cid = 1, Page = 2, Duration = 70 })),
                    "duplicate-page" => Task.FromResult(PartsBody(Part(1, 60), new VideoPage { Cid = 2, Page = 1, Duration = 70 })),
                    "missing-page" => Task.FromResult(PartsBody(Part(1, 60), Part(3, 70))),
                    "invalid-cid" => Task.FromResult(PartsBody(new VideoPage { Cid = 0, Page = 1, Duration = 60 })),
                    "zero-duration" => Task.FromResult(PartsBody(Part(1, 60), Part(2, 0))),
                    "overflow" => Task.FromResult(PartsBody(Part(1, long.MaxValue), Part(2, 1))),
                    "api-failure" => Task.FromResult("""{"code":-404,"message":"fixture missing video"}"""),
                    "timeout" => Task.FromException<string>(new TaskCanceledException("fixture timeout")),
                    _ => throw new InvalidOperationException("Unknown fixture failure.")
                };
            }
        };
        var snapshot = await LoadAsync(settings, client);
        Assert.Equal("总时长未知", snapshot.Medias[0].Duration);
        Assert.Null(snapshot.Medias[0].PartCount);
        Assert.False(snapshot.Medias[0].HasMultipleParts);
        Assert.Equal("01:44", snapshot.Medias[1].Duration);
        Assert.Equal(1, snapshot.Medias[1].PartCount);
    }

    [Fact]
    public async Task MissingIdentityDoesNotRequestASeasonOrGuessPartCount()
    {
        using var settings = new TestSettingsStore();
        var client = new TestBilibiliApiClient
        {
            GetStringAsyncHandler = (request, _) =>
            {
                Assert.EndsWith("/arc/search", new Uri(request.RequestAddress).AbsolutePath, StringComparison.Ordinal);
                return Task.FromResult(PublicationBody(Video("", 7)));
            }
        };
        var media = Assert.Single((await LoadAsync(settings, client)).Medias);
        Assert.Null(media.PartCount);
        Assert.Equal("总时长未知", media.Duration);
    }

    [Fact]
    public async Task NavigationCancellationStopsPartLookup()
    {
        using var settings = new TestSettingsStore();
        using var cancellation = new CancellationTokenSource();
        var client = new TestBilibiliApiClient
        {
            GetStringAsyncHandler = async (request, token) =>
            {
                if (new Uri(request.RequestAddress).AbsolutePath.EndsWith("/arc/search", StringComparison.Ordinal))
                {
                    return PublicationBody(Video("BV-fixture", 0));
                }
                await cancellation.CancelAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return PartsBody(Part(1, 10));
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateCoordinator(settings, client).LoadPublicationPageAsync(42, 1, 30, 0, null, cancellation.Token));
    }

    private static Task<PublicationPageSnapshot> LoadAsync(TestSettingsStore settings, TestBilibiliApiClient client) =>
        CreateCoordinator(settings, client).LoadPublicationPageAsync(42, 1, 30, 0, null, TestContext.Current.CancellationToken);

    private static UserSpacePageCoordinator CreateCoordinator(TestSettingsStore settings, TestBilibiliApiClient client) =>
        new(settings.Store, new TestWbiKeyProvider(), new TestNavigationService(),
            NullLogger<UserSpacePageCoordinator>.Instance, client);

    private static SpacePublicationListVideo Video(string bvid, long season) =>
        new() { Bvid = bvid, SeasonId = season, Length = "01:44" };

    private static VideoPage Part(int index, long duration) => new() { Cid = index, Page = index, Duration = duration };

    private static string PartsBody(params VideoPage[] parts) => JsonConvert.SerializeObject(new { code = 0, data = parts });

    private static string PublicationBody(params SpacePublicationListVideo[] videos) => JsonConvert.SerializeObject(new
    {
        code = 0,
        data = new SpacePublication
        {
            Page = new SpacePublicationPage { Count = videos.Length, Pn = 1, Ps = 30 },
            List = new SpacePublicationList { Vlist = videos }
        }
    });
}
