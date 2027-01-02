using System.Text.Json;
using System.Text.Json.Serialization;

namespace Island.Core.Models;

/// <summary>A saved style this version does not have becomes Default, instead of making the whole settings file unreadable.</summary>
public sealed class HomeStyleConverter : JsonConverter<HomeScreenStyle>
{
    public override bool HandleNull => true;

    public override HomeScreenStyle Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number) && Enum.IsDefined((HomeScreenStyle)number))
            return (HomeScreenStyle)number;
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse<HomeScreenStyle>(reader.GetString(), true, out var style) && Enum.IsDefined(style))
            return style;
        reader.Skip();
        return HomeScreenStyle.Classic;
    }

    public override void Write(Utf8JsonWriter writer, HomeScreenStyle value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
