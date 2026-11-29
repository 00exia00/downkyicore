using DownKyi.Core.BiliApi.Users.Models;
using DownKyi.Services.UserSpace;
using Microsoft.Extensions.Logging.Abstractions;

namespace DownKyi.Tests;

public sealed class UserSpacePageCoordinatorTests
{
    [Theory]
    [InlineData("""{"top_photo":"bfs/space/legacy.png","top_photo_v2":{"l_img":"https://i2.hdslb.com/bfs/space/full.png","l_200h_img":"https://i1.hdslb.com/bfs/space/short.png"}}""",
        "https://i2.hdslb.com/bfs/space/full.png")]
    [InlineData("""{"top_photo_v2":{"l_img":"","l_200h_img":"//i1.hdslb.com/bfs/space/short.png"}}""", "https://i1.hdslb.com/bfs/space/short.png")]
    [InlineData("""{"top_photo_v2":{},"top_photo":"bfs/space/legacy.png"}""", "https://i0.hdslb.com/bfs/space/legacy.png")]
    [InlineData("""{"top_photo":"/bfs/space/legacy.png"}""", "https://i0.hdslb.com/bfs/space/legacy.png")]
    [InlineData("""{"top_photo":"http://media.invalid/header.jpg"}""", "https://media.invalid/header.jpg")]
    [InlineData("""{"top_photo":"https://media.invalid/header.jpg"}""", "https://media.invalid/header.jpg")]
    [InlineData("""{"top_photo_v2":null,"top_photo":""}""", null)]
    [InlineData("""{"top_photo":"file:///header.jpg"}""", null)]
    public async Task PublicProfileUsesProfileBackgroundWithoutCallingTheRetiredEndpoint(string photoFields, string? expectedBackground)
    {
        var profile = Newtonsoft.Json.Linq.JObject.Parse(photoFields);
        profile["name"] = "fixture";
        var requests = new List<string>();
        var client = new TestBilibiliApiClient
        {
            GetStringAsyncHandler = (request, _) =>
            {
                var path = new Uri(request.RequestAddress).AbsolutePath;
                requests.Add(path);
                var body = path switch
                {
                    "/x/space/wbi/acc/info" => Newtonsoft.Json.JsonConvert.SerializeObject(new
                    { code = 0, data = profile }),
                    "/x/space/wbi/arc/search" => """{"code":0,"data":{"list":{"tlist":{},"vlist":[]},"page":{"count":0}}}""",
                    "/x/polymer/web-space/seasons_series_list" => """{"code":0,"data":{"items_lists":{}}}""",
                    "/x/v3/fav/folder/created/list" => """{"code":0,"data":{"list":[],"has_more":false}}""",
                    "/x/relation/stat" or "/x/space/upstat" => """{"code":0,"data":{}}""",
                    _ => throw new InvalidOperationException("Unexpected public-profile endpoint.")
                };
                return Task.FromResult(body);
            }
        };
        var coordinator = new UserSpaceLoadCoordinator(new TestWbiKeyProvider(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<UserSpaceLoadCoordinator>.Instance, client);

        var snapshot = await coordinator.LoadAsync(42, TestContext.Current.CancellationToken);

        Assert.Equal("fixture", snapshot.User?.Name);
        Assert.Equal(expectedBackground, snapshot.Background);
        Assert.DoesNotContain("/ajax/settings/getSettings", requests);
    }

    [Fact]
    public async Task PreCanceledPublicationLoadDoesNotStartApiWork()
    {
        using var settings = new TestSettingsStore();
        var coordinator = CreateCoordinator(settings);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.LoadPublicationPageAsync(
            42,
            1,
            30,
            0,
            null,
            cancellation.Token));
    }

    [Fact]
    public void PublicationMappingPreservesServerTotalAndMediaIdentity()
    {
        var publication = new SpacePublication
        {
            Page = new SpacePublicationPage { Count = 35, Pn = 2, Ps = 30 },
            List = new SpacePublicationList
            {
                Vlist =
                [
                    new SpacePublicationListVideo
                    {
                        Aid = 100,
                        Bvid = "BV1fixture01",
                        Title = "fixture",
                        Length = "01:30",
                        Created = 1_700_000_000,
                        Play = 12,
                        Pic = "cover"
                    }
                ]
            }
        };

        var result = UserSpacePageCoordinator.MapPublicationPage(
            publication,
            new TestNavigationService(),
            NullLogger.Instance,
            CancellationToken.None);

        Assert.Equal(35, result.TotalCount);
        Assert.Equal("BV1fixture01", Assert.Single(result.Medias).Bvid);
    }

    [Fact]
    public async Task PreCanceledProfileLoadDoesNotStartApiWork()
    {
        using var settings = new TestSettingsStore();
        var coordinator = CreateCoordinator(settings);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.LoadMyProfileAsync(42, cancellation.Token));
    }

    [Fact]
    public async Task PreCanceledStatsLoadDoesNotStartApiWork()
    {
        using var settings = new TestSettingsStore();
        var coordinator = CreateCoordinator(settings);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.LoadMyStatsAsync(42, cancellation.Token));
    }

    [Fact]
    public async Task PreCanceledBangumiLoadDoesNotStartApiWork()
    {
        using var settings = new TestSettingsStore();
        var coordinator = CreateCoordinator(settings);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.LoadBangumiFollowPageAsync(
            42,
            BangumiType.ANIME,
            1,
            15,
            cancellation.Token));
    }

    [Fact]
    public void DynamicMappingIncludesOnlyOwnVideoPostsAndDeduplicatesArchives()
    {
        static SpaceDynamicItem Item(string type, long author, string bvid) => new()
        {
            Type = type,
            Modules = new SpaceDynamicModules
            {
                Author = new SpaceDynamicAuthor { Mid = author },
                Dynamic = new SpaceDynamicContent
                {
                    Major = new SpaceDynamicMajor
                    {
                        Type = "MAJOR_TYPE_ARCHIVE",
                        Archive = new SpaceDynamicArchive { Bvid = bvid, Title = "fixture" }
                    }
                }
            }
        };
        var page = new SpaceDynamicPage { HasMore = true, Offset = "next" };
        page.Items.Add(Item("DYNAMIC_TYPE_AV", 42, "BV1fixture"));
        page.Items.Add(Item("DYNAMIC_TYPE_AV", 42, "bv1FIXTURE"));
        page.Items.Add(Item("DYNAMIC_TYPE_FORWARD", 42, "BV-repost"));
        page.Items.Add(Item("DYNAMIC_TYPE_AV", 99, "BV-other"));
        page.Items.Add(Item("DYNAMIC_TYPE_DRAW", 42, "BV-draw"));
        var mapped = UserSpacePageCoordinator.MapDynamicVideoPage(42, page, new TestNavigationService());
        Assert.Equal("BV1fixture", Assert.Single(mapped.Medias).Bvid);
        Assert.True(mapped.HasMore);
        Assert.Equal("next", mapped.Offset);
    }

    private static UserSpacePageCoordinator CreateCoordinator(TestSettingsStore settings)
    {
        return new UserSpacePageCoordinator(
            settings.Store,
            new TestWbiKeyProvider(),
            new TestNavigationService(),
            NullLogger<UserSpacePageCoordinator>.Instance,
            new TestBilibiliApiClient());
    }

    [Fact]
    public async Task PersonalProfileDoesNotCallRetiredSpaceSettingsEndpoint()
    {
        using var settings = new TestSettingsStore();
        var requests = new List<string>();
        var client = new TestBilibiliApiClient
        {
            GetStringAsyncHandler = (request, _) =>
            {
                var path = new Uri(request.RequestAddress).AbsolutePath;
                requests.Add(path);
                return Task.FromResult(path switch
                {
                    "/x/space/myinfo" => """{"code":0,"data":{"name":"fixture profile","level":6}}""",
                    _ => throw new InvalidOperationException("Unexpected profile endpoint.")
                });
            }
        };
        var coordinator = new UserSpacePageCoordinator(
            settings.Store,
            new TestWbiKeyProvider(),
            new TestNavigationService(),
            NullLogger<UserSpacePageCoordinator>.Instance,
            client);

        var profile = await coordinator.LoadMyProfileAsync(42, TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.NotNull(profile);
        Assert.Equal("fixture profile", profile.UserName);
        Assert.StartsWith("avares://DownKyi.Desktop/Resources/backgound/", profile.Background, StringComparison.Ordinal);
        Assert.Equal(["/x/space/myinfo"], requests);
    }
}
