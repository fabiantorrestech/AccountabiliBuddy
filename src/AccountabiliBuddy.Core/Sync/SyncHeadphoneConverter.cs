using System.Text.Json;
using System.Text.Json.Serialization;

namespace AccountabiliBuddy.Core.Sync;

/// <summary>
/// Reads and writes a <see cref="SyncHeadphone"/> as <c>{ "id", "connectedAt" }</c> (ADR 96), in a file's <c>noise.headphone</c> and in
/// a takeover pause's request. Lenient, as on the phone: a value that isn't an object, an id that isn't 32 hex characters or a missing or
/// unreadable time reads as null, never failing the rest. Upper-case hex is read as lower case. The time is written in UTC.
/// </summary>
public sealed class SyncHeadphoneConverter : JsonConverter<SyncHeadphone?>
{
    private const int IdLength = 32;

    public override SyncHeadphone? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        return FromElement(document.RootElement);
    }

    public override void Write(Utf8JsonWriter writer, SyncHeadphone? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("id", value.Id);
        writer.WriteString("connectedAt", value.ConnectedAt.ToUniversalTime());
        writer.WriteEndObject();
    }

    /// <summary>The headphones in <paramref name="element"/>; null when it can't be read.</summary>
    public static SyncHeadphone? FromElement(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("id", out JsonElement idElement) || idElement.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("connectedAt", out JsonElement atElement) || atElement.ValueKind != JsonValueKind.String
            || !atElement.TryGetDateTimeOffset(out DateTimeOffset connectedAt))
        {
            return null;
        }

        string id = idElement.GetString()!.ToLowerInvariant();
        if (id.Length != IdLength || !id.All(IsLowerHex))
        {
            return null;
        }

        return new SyncHeadphone(id, connectedAt);
    }

    private static bool IsLowerHex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f';
}
