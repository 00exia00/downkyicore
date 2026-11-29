using DownKyi.Core.BiliApi.VideoStream.Models;

namespace DownKyi.Core.BiliApi.VideoStream;

public static partial class VideoStreamApi
{
    private static bool IsMediaAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static bool HasAddress(PlayUrlDashVideo track) =>
        IsMediaAddress(track.BaseAddress) || track.BackupUrl.Any(IsMediaAddress);

    private static PlayUrlDashVideo[] MergeTracks(IEnumerable<PlayUrlDashVideo> tracks) =>
        tracks.Where(HasAddress).GroupBy(track => (track.Id, track.CodecId)).Select(group =>
        {
            var track = group.First();
            var addresses = group.SelectMany(item => new[] { item.BaseAddress }.Concat(item.BackupUrl))
                .Where(IsMediaAddress).Distinct(StringComparer.Ordinal).ToArray();
            track.BaseAddress = addresses[0];
            track.BackupUrl = addresses.Skip(1).ToArray();
            return track;
        }).ToArray();

    private static PlayUrlDashVideo FirstTrack(PlayUrlDashVideo[] tracks) =>
        tracks.Length > 0 ? tracks[0] : new PlayUrlDashVideo();

    private static PlayUrl? NormalizePlayback(PlayUrl? payload)
    {
        if (payload == null)
        {
            return null;
        }

        var dash = payload.Dash;
        dash.Video = MergeTracks(dash.Video);
        dash.Audio = MergeTracks(dash.Audio);
        if (dash.Dolby != null)
        {
            dash.Dolby.Audio = MergeTracks(dash.Dolby.Audio ?? []);
        }
        if (dash.Flac?.Audio is { } flac)
        {
            dash.Flac.Audio = FirstTrack(MergeTracks([flac]));
        }
        // A multipart DURL is usable only if every segment can be fetched.
        if (payload.Durl.Any(segment => !IsMediaAddress(segment.SourceAddress)
                && !segment.BackupUrl.Any(IsMediaAddress)))
        {
            payload.Durl = [];
        }
        foreach (var segment in payload.Durl)
        {
            var addresses = new[] { segment.SourceAddress }.Concat(segment.BackupUrl)
                .Where(IsMediaAddress).Distinct(StringComparer.Ordinal).ToArray();
            segment.SourceAddress = addresses[0];
            segment.BackupUrl = addresses.Skip(1).ToArray();
        }
        return payload;
    }
}
