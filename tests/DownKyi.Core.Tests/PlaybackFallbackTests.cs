using DownKyi.Core.BiliApi;
using DownKyi.Core.BiliApi.Sign;
using DownKyi.Core.BiliApi.VideoStream;
using DownKyi.Core.BiliApi.VideoStream.Models;
using Newtonsoft.Json;

namespace DownKyi.Core.Tests;

public sealed class PlaybackFallbackTests
{
    [Theory]
    [InlineData("<script>window.__playinfo__={0}</script>")]
    [InlineData("<script type='text/javascript'>\nwindow.__playinfo__ = \n{0};\n</script>")]
    public async Task WebpageAssignmentAcceptsWhitespaceAndScriptAttributes(string markup)
    {
        var body = JsonConvert.SerializeObject(new { code = 0, data = CreatePayload(80, true) });
        var count = 0;
        var client = new StubBilibiliApiClient((_, _) =>
        {
            count++;
            return Task.FromResult(string.Format(System.Globalization.CultureInfo.InvariantCulture, markup, body));
        });

        var payload = await client.GetVideoPlayUrlWithFallbackAsync(Keys, 1702204169, 1, "BV1fixture", 2, 1,
            new PlaybackRequirements(80, true, true), true, TestContext.Current.CancellationToken);

        Assert.Equal(80, Assert.Single(payload!.Dash.Video).Id);
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("{\"is_preview\":true,\"durl\":[{\"order\":1}]}")]
    [InlineData("{\"dash\":null,\"durl\":[{\"order\":1}]}")]
    public async Task PreviewOrMalformedWebPayloadFallsBackToTheValidatedApi(string payloadBody)
    {
        var count = 0;
        var apiBody = JsonConvert.SerializeObject(new { code = 0, data = CreatePayload(80, true) });
        var client = new StubBilibiliApiClient((request, _) =>
        {
            count++;
            return Task.FromResult(new Uri(request.RequestAddress).Host == "www.bilibili.com"
                ? "<script>window.__playinfo__={\"code\":0,\"data\":" + payloadBody + "}</script>"
                : apiBody);
        });

        var payload = await client.GetVideoPlayUrlWithFallbackAsync(Keys, 1702204169, 1, "BV1fixture", 2, 1,
            new PlaybackRequirements(80, true, true), true, TestContext.Current.CancellationToken);

        Assert.Equal(80, Assert.Single(payload!.Dash.Video).Id);
        Assert.Equal(2, count);
    }

    private static readonly WbiKeys Keys = new("12345678901234567890123456789012", "abcdefghijklmnopqrstuvwxyzABCDEF");

    [Theory]
    [InlineData(true, 80, true, 64, true, 1, 80)]
    [InlineData(true, 64, true, 80, true, 2, 80)]
    [InlineData(true, 80, false, 0, true, 2, 80)]
    [InlineData(true, 0, true, 80, false, 2, 80)]
    [InlineData(true, 32, true, 64, true, 2, 64)]
    [InlineData(true, 32, true, 64, false, 2, 64)]
    [InlineData(true, 64, false, 32, true, 2, 64)]
    [InlineData(false, 32, true, 64, false, 2, 64)]
    [InlineData(false, 64, false, 32, true, 2, 64)]
    [InlineData(false, 80, true, 64, true, 2, 80)]
    [InlineData(false, 64, true, 80, true, 1, 80)]
    public async Task SourceSelectionPreservesRequiredMediaAndBestAvailableQuality(
        bool preferWeb, int webQuality, bool webAudio, int apiQuality, bool apiAudio,
        int expectedRequests, int expectedQuality)
    {
        var requests = new List<string>();
        var client = new StubBilibiliApiClient((request, _) =>
        {
            var web = new Uri(request.RequestAddress).Host == "www.bilibili.com";
            requests.Add(web ? "web" : "api");
            var body = JsonConvert.SerializeObject(new
            {
                code = 0,
                data = CreatePayload(web ? webQuality : apiQuality, web ? webAudio : apiAudio)
            });
            return Task.FromResult(web ? $"<script>window.__playinfo__={body}</script>" : body);
        });

        var result = await client.GetVideoPlayUrlWithFallbackAsync(Keys, 1702204169, 1, "BV1fixture", 2, 1,
            new PlaybackRequirements(80, Audio: true, Video: true), preferWeb, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(expectedQuality, result.Dash.Video.Max(video => video.Id));
        Assert.Single(result.Dash.Audio);
        Assert.Equal(expectedRequests, requests.Count);
        Assert.Equal(preferWeb ? "web" : "api", requests[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerCancellationNeverStartsAnAlternateSource(bool preferWeb)
    {
        using var cancellation = new CancellationTokenSource();
        var count = 0;
        var client = new StubBilibiliApiClient(async (_, token) =>
        {
            count++;
            await cancellation.CancelAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return string.Empty;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetVideoPlayUrlWithFallbackAsync(
            Keys, 1702204169, 1, "BV1fixture", 2, 1, new PlaybackRequirements(80, true, true), preferWeb, cancellation.Token));

        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(-404, 1)]
    [InlineData(-101, 1)]
    [InlineData(-352, 1)]
    [InlineData(-500, 2)]
    [InlineData(-509, 2)]
    public async Task OnlyTransientApiFailuresReceiveOneRetry(int code, int expectedRequests)
    {
        var count = 0;
        var client = new StubBilibiliApiClient((_, _) =>
        {
            count++;
            return Task.FromResult(JsonConvert.SerializeObject(new { code, message = "fixture failure" }));
        });

        var error = await Assert.ThrowsAsync<BilibiliApiResponseException>(() => client.GetVideoPlayUrlAsync(
            Keys, 1702204169, 1, "BV1fixture", 2, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(code, error.Code);
        Assert.Equal(expectedRequests, count);
    }

    [Theory]
    [InlineData("data")]
    [InlineData("result")]
    [InlineData("video_info")]
    public async Task BangumiWebFallbackAcceptsKnownPlaybackEnvelopeShapes(string envelope)
    {
        var payload = CreatePayload(80, audio: true);
        var body = envelope switch
        {
            "data" => JsonConvert.SerializeObject(new { code = 0, data = payload }),
            "result" => JsonConvert.SerializeObject(new { code = 0, result = payload }),
            _ => JsonConvert.SerializeObject(new { code = 0, result = new { video_info = payload } })
        };
        var requests = new List<Uri>();
        var client = new StubBilibiliApiClient((request, _) =>
        {
            var uri = new Uri(request.RequestAddress);
            requests.Add(uri);
            return Task.FromResult(uri.Host == "www.bilibili.com"
                ? $"<script>window.__playinfo__={body}</script>"
                : """{"code":-404,"message":"fixture"}""");
        });

        var result = await client.GetBangumiPlayUrlWithFallbackAsync(1, "BV1fixture", 2, 3489,
            new PlaybackRequirements(80, true, true), preferWebPage: false, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(80, Assert.Single(result.Dash.Video).Id);
        Assert.Equal(2, requests.Count);
        Assert.Equal("/bangumi/play/ep3489", requests[1].AbsolutePath);
    }

    [Theory]
    [InlineData(80, 7, 30280)]
    [InlineData(64, 12, 30280)]
    [InlineData(80, 12, 30232)]
    public async Task ExactCapabilitiesMustExistOnUsableTracks(int quality, int codec, int audioQuality)
    {
        var web = CreatePayload(quality, true);
        web.Dash.Video[0].CodecId = codec;
        web.Dash.Audio[0].Id = audioQuality;
        var api = CreatePayload(80, true);
        api.Dash.Video[0].CodecId = 12;
        var requests = 0;
        var client = new StubBilibiliApiClient((request, _) =>
        {
            requests++;
            var isWeb = new Uri(request.RequestAddress).Host == "www.bilibili.com";
            var body = JsonConvert.SerializeObject(new { code = 0, data = isWeb ? web : api });
            return Task.FromResult(isWeb ? $"<script>window.__playinfo__={body}</script>" : body);
        });

        var result = await client.GetVideoPlayUrlWithFallbackAsync(Keys, 1702204169, 1, "BV1fixture", 2, 1,
            new PlaybackRequirements(80, true, true, 12, 30280), true, TestContext.Current.CancellationToken);

        Assert.Equal(2, requests);
        Assert.Contains(result!.Dash.Video, track => track.Id == 80 && track.CodecId == 12);
        Assert.Contains(result.Dash.Audio, track => track.Id == 30280);
    }

    [Fact]
    public async Task ComplementarySourcesKeepAlternateAddressesAndDiscardEmptyTracks()
    {
        var web = CreatePayload(80, false);
        web.Dash.Video[0].BaseAddress = string.Empty;
        web.Dash.Video[0].BackupUrl = ["https://media.invalid/web-backup"];
        var api = CreatePayload(80, true);
        var client = new StubBilibiliApiClient((request, _) =>
        {
            var isWeb = new Uri(request.RequestAddress).Host == "www.bilibili.com";
            var body = JsonConvert.SerializeObject(new { code = 0, data = isWeb ? web : api });
            return Task.FromResult(isWeb ? $"<script>window.__playinfo__={body}</script>" : body);
        });

        var result = await client.GetVideoPlayUrlWithFallbackAsync(Keys, 1702204169, 1, "BV1fixture", 2, 1,
            new PlaybackRequirements(80, true, true), true, TestContext.Current.CancellationToken);

        var video = Assert.Single(result!.Dash.Video);
        Assert.Equal("https://media.invalid/web-backup", video.BaseAddress);
        Assert.Contains("https://media.invalid/video", video.BackupUrl);
        Assert.Single(result.Dash.Audio);
    }

    [Fact]
    public async Task MissingRequiredAudioHasATypedFailure()
    {
        var body = JsonConvert.SerializeObject(new { code = 0, data = CreatePayload(80, false) });
        var client = new StubBilibiliApiClient((request, _) => Task.FromResult(
            new Uri(request.RequestAddress).Host == "www.bilibili.com"
                ? $"<script>window.__playinfo__={body}</script>" : body));

        var error = await Assert.ThrowsAsync<BilibiliApiResponseException>(() =>
            client.GetVideoPlayUrlWithFallbackAsync(Keys, 1702204169, 1, "BV1fixture", 2, 1,
                new PlaybackRequirements(80, true, true), true, TestContext.Current.CancellationToken));

        Assert.Equal(BilibiliFailureKind.MissingMedia, error.FailureKind);
    }

    private static PlayUrl CreatePayload(int quality, bool audio) => new()
    {
        Dash = new PlayUrlDash
        {
            Video = quality > 0 ? [new PlayUrlDashVideo { Id = quality, CodecId = 7, BaseAddress = "https://media.invalid/video" }] : [],
            Audio = audio ? [new PlayUrlDashVideo { Id = 30280, BaseAddress = "https://media.invalid/audio" }] : []
        }
    };
}
