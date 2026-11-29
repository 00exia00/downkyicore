using DownKyi.Core.BiliApi.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DownKyi.Core.BiliApi.Users.Models;

// https://space.bilibili.com/ajax/settings/getSettings?mid={mid}
public class SpaceSettingsOrigin : BaseModel
{
    [JsonProperty("status")] public bool Status { get; set; }
    [JsonProperty("data")]
    [JsonConverter(typeof(SpaceSettingsDataConverter))]
    public SpaceSettings? Data { get; set; }
}

/// <summary>
/// Accepts the legacy settings object and the empty array returned when no
/// custom space settings exist.
/// </summary>
internal sealed class SpaceSettingsDataConverter : JsonConverter
{
    public override bool CanWrite => false;

    public override bool CanConvert(Type objectType)
    {
        return objectType == typeof(SpaceSettings);
    }

    public override object? ReadJson(
        JsonReader reader,
        Type objectType,
        object? existingValue,
        JsonSerializer serializer)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(serializer);
        if (reader.TokenType == JsonToken.Null)
        {
            return null;
        }

        var token = JToken.Load(reader);
        return token switch
        {
            JObject settings => settings.ToObject<SpaceSettings>(serializer),
            JArray { Count: 0 } => new SpaceSettings(),
            _ => throw new JsonSerializationException("Space settings data must be an object or an empty array.")
        };
    }

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        throw new NotSupportedException();
    }
}

public class SpaceSettings : BaseModel
{
    // ...
    [JsonProperty("toutu")] public SpaceSettingsToutu Toutu { get; set; } = new();
}
