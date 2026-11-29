using System.Collections.Generic;
using System.Threading.Tasks;
using DownKyi.Core.BiliApi.VideoStream;
using DownKyi.Core.BiliApi.VideoStream.Models;
using DownKyi.Presentation;

namespace DownKyi.Services;

internal interface IInfoService
{
    VideoInfoView? GetVideoView(System.Threading.CancellationToken cancellationToken = default);

    IList<VideoSection>? GetVideoSections(bool noUgc, System.Threading.CancellationToken cancellationToken = default);

    IList<VideoPage>? GetVideoPages(System.Threading.CancellationToken cancellationToken = default);

    // Most services already return resolved page identities in their metadata.
    Task ResolvePageIdentityAsync(VideoPage page, System.Threading.CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    Task<PlayUrl?> GetVideoStreamAsync(VideoPage page, PlaybackRequirements requirements,
        System.Threading.CancellationToken cancellationToken) => GetVideoStreamAsync(page, cancellationToken);

    Task<PlayUrl?> GetVideoStreamAsync(
        VideoPage page,
        System.Threading.CancellationToken cancellationToken = default);
}
