using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Deck;

// Reject over-precision rather than letting the decimal parser round a cloud amount.
internal sealed class SyncDecimal:JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
    {
        if(reader.TokenType!=JsonTokenType.String || reader.GetString() is not {Length:>0 and <=32} text ||
            !decimal.TryParse(text,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,out var value) || value.ToString(CultureInfo.InvariantCulture)!=text)
            throw new JsonException();
        return value;
    }
    public override void Write(Utf8JsonWriter writer,decimal value,JsonSerializerOptions options)=>
        writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
}
