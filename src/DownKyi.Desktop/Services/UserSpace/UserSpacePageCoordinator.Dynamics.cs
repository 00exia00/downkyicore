using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using DownKyi.Application.Desktop;
using DownKyi.Core.BiliApi.Users;
using DownKyi.Core.BiliApi.Users.Models;
using DownKyi.Presentation;

namespace DownKyi.Services.UserSpace;

internal sealed partial class UserSpacePageCoordinator
{
    public async Task<DynamicVideoPageSnapshot> LoadDynamicVideoPageAsync(
        long mid, string? offset, CancellationToken cancellationToken)
    {
        var page = await _client.GetDynamicPageAsync(mid, offset, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return MapDynamicVideoPage(mid, page, _navigationService);
    }

    internal static DynamicVideoPageSnapshot MapDynamicVideoPage(
        long mid, SpaceDynamicPage page, IAppNavigationService navigation)
    {
        var result = new List<PublicationMedia>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in page.Items)
        {
            var author = item.Modules?.Author;
            var major = item.Modules?.Dynamic?.Major;
            var archive = major?.Archive;
            if (item.Type != "DYNAMIC_TYPE_AV" || author?.Mid != mid
                || major?.Type != "MAJOR_TYPE_ARCHIVE" || archive == null
                || string.IsNullOrWhiteSpace(archive.Bvid) || !seen.Add(archive.Bvid))
            {
                continue;
            }

            result.Add(new PublicationMedia(navigation, AppRoute.Publication)
            {
                Avid = archive.Aid,
                Bvid = archive.Bvid,
                Title = archive.Title,
                CoverUrl = archive.Cover,
                Duration = archive.Duration,
                PlayNumber = archive.Stat?.Play ?? "--",
                CreateTime = DateTimeOffset.FromUnixTimeSeconds(author.PublishedAt)
                    .ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture)
            });
        }
        return new DynamicVideoPageSnapshot(result, page.HasMore, page.Offset);
    }
}
