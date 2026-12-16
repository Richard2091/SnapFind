using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace SnapFind.Protocol;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(IpcEnvelope))]
[JsonSerializable(typeof(IpcError))]
[JsonSerializable(typeof(SearchRequest))]
[JsonSerializable(typeof(SearchResultDto))]
[JsonSerializable(typeof(FileRule[]))]
[JsonSerializable(typeof(SearchResponse))]
[JsonSerializable(typeof(VolumeStatusDto))]
[JsonSerializable(typeof(StatusResponse))]
[JsonSerializable(typeof(ReindexRequest))]
[JsonSerializable(typeof(ReindexResponse))]
[JsonSerializable(typeof(IndexProgressEvent))]
[JsonSerializable(typeof(IndexReadyEvent))]
[JsonSerializable(typeof(JsonElement))]
public sealed partial class SnapFindJsonContext : JsonSerializerContext
{
    public static JsonElement SerializeToElement<T>(T value, JsonTypeInfo<T> typeInfo)
        => JsonSerializer.SerializeToElement(value, typeInfo);

    public static T? DeserializePayload<T>(JsonElement? element, JsonTypeInfo<T> typeInfo)
    {
        if (element is not { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } json)
        {
            return default;
        }

        return json.Deserialize(typeInfo);
    }
}
