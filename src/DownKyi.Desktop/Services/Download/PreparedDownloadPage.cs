using DownKyi.ViewModels.DownloadManager;

namespace DownKyi.Services.Download;

internal sealed record PreparedDownloadPage(DownloadingItem Item, bool AutoAddNumberSuffix);
