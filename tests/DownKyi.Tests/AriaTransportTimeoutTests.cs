using System.Net;
using DownKyi.Core.Aria2cNet.Client;
using DownKyi.Core.Aria2cNet.Server;
using DownKyi.Domain.Downloads;
using DownKyi.Services.Download;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace DownKyi.Tests;

public sealed class AriaTransportTimeoutTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddressTimeoutRetriesThenUsesBackupThroughTheRealBackend(bool wrappedTimeout)
    {
        using var settings = new TestSettingsStore();
        var requests = new List<string>();
        var rpcMethods = new List<string>();
        using var handler = new ProbeHandler((request, _) =>
        {
            var host = request.RequestUri!.Host;
            requests.Add(host);
            return host == "primary.invalid"
                ? Task.FromException<HttpResponseMessage>(CreateTimeout(wrappedTimeout))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent));
        });
        using var backend = CreateBackend(settings, handler, rpcMethods);
        var coordinator = new DownloadTransferCoordinator(backend, new DownloadRetryPolicy(5, TimeSpan.Zero),
            TimeProvider.System, NullLogger<DownloadTransferCoordinator>.Instance);

        var result = await coordinator.TransferAsync(CreateRequest(TestContext.Current.CancellationToken),
            static _ => Task.FromResult<IReadOnlyList<string>>([]), TestContext.Current.CancellationToken);

        Assert.Equal(DownloadTransferOutcome.Succeeded, result.Outcome);
        Assert.Equal(["primary.invalid", "primary.invalid", "backup.invalid"], requests);
        Assert.Equal(["aria2.addUri", "aria2.tellStatus"], rpcMethods);
    }

    [Fact]
    public async Task RepeatedAddressTimeoutStopsAtTheRetryBudget()
    {
        using var settings = new TestSettingsStore();
        var requests = 0;
        using var handler = new ProbeHandler((_, _) =>
        {
            requests++;
            return Task.FromException<HttpResponseMessage>(CreateTimeout(true));
        });
        var rpcMethods = new List<string>();
        using var backend = CreateBackend(settings, handler, rpcMethods);
        var coordinator = new DownloadTransferCoordinator(backend, new DownloadRetryPolicy(3, TimeSpan.Zero),
            TimeProvider.System, NullLogger<DownloadTransferCoordinator>.Instance);
        var result = await coordinator.TransferAsync(CreateRequest(TestContext.Current.CancellationToken),
            static _ => Task.FromResult<IReadOnlyList<string>>([]), TestContext.Current.CancellationToken);
        Assert.Equal(3, requests);
        Assert.Equal(DownloadTransferFailureKind.TransientNetwork, result.FailureKind);
        Assert.Equal("download.transfer.network", result.ErrorCode);
        Assert.Empty(rpcMethods);
    }

    [Fact]
    public async Task CallerCancellationIsNotConvertedToARetry()
    {
        using var settings = new TestSettingsStore();
        using var cancellation = new CancellationTokenSource();
        var requests = 0;
        using var handler = new ProbeHandler(async (_, token) =>
        {
            requests++;
            await cancellation.CancelAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new HttpResponseMessage(HttpStatusCode.PartialContent);
        });
        var rpcMethods = new List<string>();
        using var backend = CreateBackend(settings, handler, rpcMethods);
        var coordinator = new DownloadTransferCoordinator(backend, new DownloadRetryPolicy(5, TimeSpan.Zero),
            TimeProvider.System, NullLogger<DownloadTransferCoordinator>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.TransferAsync(
            CreateRequest(cancellation.Token), static _ => Task.FromResult<IReadOnlyList<string>>([]), cancellation.Token));
        Assert.Equal(1, requests);
        Assert.Empty(rpcMethods);
    }

    private static OperationCanceledException CreateTimeout(bool wrapped) => wrapped
        ? new TaskCanceledException("fixture timeout", new TimeoutException("ConnectTimeout"))
        : new OperationCanceledException("fixture transport cancellation");

    private static Aria2TransferBackend CreateBackend(
        TestSettingsStore settings, HttpMessageHandler handler, List<string> rpcMethods)
    {
        var client = new AriaClient("http://127.0.0.1", 6800, string.Empty, (_, json, _) =>
        {
            var method = JObject.Parse(json)["method"]!.Value<string>()!;
            rpcMethods.Add(method);
            return Task.FromResult<string?>(method switch
            {
                "aria2.addUri" => """{"jsonrpc":"2.0","id":"fixture","result":"fixture-gid"}""",
                "aria2.tellStatus" => """{"jsonrpc":"2.0","id":"fixture","result":{"gid":"fixture-gid","status":"complete","totalLength":"1","completedLength":"1","downloadSpeed":"0"}}""",
                _ => throw new InvalidOperationException("Unexpected RPC call.")
            });
        });
        AriaDownloadAddressResolver? resolver = AriaDownloadAddressResolver.CreateForTest(handler);
        try
        {
            var backend = new Aria2TransferBackend(settings.Store.Current.Network, client, new AriaRuntimeClientRegistry(),
                new DownloadDiagnosticLogger(NullLogger<DownloadDiagnosticLogger>.Instance),
                new AriaServer(NullLoggerFactory.Instance), NullLoggerFactory.Instance,
                NullLogger<Aria2TransferBackend>.Instance, ownsAriaServer: false, localEndpoint: null, resolver);
            resolver = null;
            return backend;
        }
        finally
        {
            resolver?.Dispose();
        }
    }

    private static DownloadTransferRequest CreateRequest(CancellationToken token) => new(
        new DownloadTaskId("timeout-fixture"), null, ["https://primary.invalid/media", "https://backup.invalid/media"],
        Path.GetTempPath(), $"downkyi-timeout-{Guid.NewGuid():N}", 0,
        static () => { }, static () => false, static _ => { },
        static (_, _) => Task.CompletedTask, static (_, _) => Task.CompletedTask, static _ => { }, token);

    private sealed class ProbeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
