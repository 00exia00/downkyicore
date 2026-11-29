using DownKyi.Core.BiliApi.Models;
using Newtonsoft.Json;

namespace DownKyi.Core.BiliApi.Users.Models;

// https://api.bilibili.com/x/space/acc/info?mid={mid}
public class UserInfoForSpaceOrigin : BaseModel
{
    //[JsonProperty("code")]
    //public int Code { get; set; }
    //[JsonProperty("message")]
    //public string Message { get; set; } = string.Empty;
    //[JsonProperty("ttl")]
    //public int Ttl { get; set; }
    [JsonProperty("data")] public UserInfoForSpace? Data { get; set; }
}

public class UserInfoForSpace : BaseModel
{
    [JsonProperty("mid")] public long Mid { get; set; }
    [JsonProperty("name")] public string Name { get; set; } = string.Empty;
    [JsonProperty("sex")] public string Sex { get; set; } = string.Empty;

    [JsonProperty("face")] public string Face { get; set; } = string.Empty;

    // face_nft
    [JsonProperty("sign")] public string Sign { get; set; } = string.Empty;

    // rank
    [JsonProperty("level")] public int Level { get; set; }

    // jointime
    // moral
    // silence
    // coins
    //[JsonProperty("fans_badge")]
    //public bool FansBadge { get; set; }
    // fans_medal
    // official
    [JsonProperty("vip")] public UserInfoVip? Vip { get; set; }

    // pendant
    // nameplate
    // user_honour_info
    [JsonProperty("is_followed")] public bool IsFollowed { get; set; }

    [JsonProperty("top_photo")] public string TopPhoto { get; set; } = string.Empty;
    [JsonProperty("top_photo_v2")] public SpaceTopPhoto? TopPhotoV2 { get; set; }

    [JsonIgnore]
    public Uri? BackgroundUri => ResolvePhotoUri(TopPhotoV2?.LargeImage)
        ?? ResolvePhotoUri(TopPhotoV2?.BannerImage)
        ?? ResolvePhotoUri(TopPhoto);

    private static Uri? ResolvePhotoUri(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;

        var url = address.Trim();
        if (url.StartsWith("bfs/", StringComparison.Ordinal) || url.StartsWith("/bfs/", StringComparison.Ordinal))
        {
            url = "https://i0.hdslb.com/" + url.TrimStart('/');
        }
        else if (url.StartsWith("//", StringComparison.Ordinal))
        {
            url = "https:" + url;
        }
        else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url["http://".Length..];
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : null;
    }
}

public sealed class SpaceTopPhoto : BaseModel
{
    [JsonProperty("l_img")] public string? LargeImage { get; set; }
    [JsonProperty("l_200h_img")] public string? BannerImage { get; set; }
}
