using DownKyi.Core.BiliApi;
using DownKyi.Core.BiliApi.Users;

namespace DownKyi.Core.Tests;

public sealed class DynamicFeedContractTests
{
    [Theory]
    [InlineData("")]
    [InlineData("cursor")]
    public async Task ContinuationRequiresANewNonemptyCursor(string nextOffset)
    {
        var client = new StubBilibiliApiClient((request, _) =>
        {
            var uri = new Uri(request.RequestAddress);
            Assert.Equal("/x/polymer/web-dynamic/v1/feed/space", uri.AbsolutePath);
            Assert.Contains("host_mid=42", uri.Query, StringComparison.Ordinal);
            Assert.Contains("offset=cursor", uri.Query, StringComparison.Ordinal);
            return Task.FromResult(Newtonsoft.Json.JsonConvert.SerializeObject(new
            { code = 0, data = new { has_more = true, offset = nextOffset, items = Array.Empty<object>() } }));
        });
        await Assert.ThrowsAsync<BilibiliApiResponseException>(() =>
            client.GetDynamicPageAsync(42, "cursor", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EmptyPageWithNewCursorCanContinue()
    {
        var client = new StubBilibiliApiClient((_, _) => Task.FromResult(
            """{"code":0,"data":{"has_more":true,"offset":"next","items":[]}}"""));
        var page = await client.GetDynamicPageAsync(42, null, TestContext.Current.CancellationToken);
        Assert.True(page.HasMore);
        Assert.Equal("next", page.Offset);
        Assert.Empty(page.Items);
    }
}
