using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ekom.Payments.Straumur;

/// <summary>
/// Writes a UTC date and time with exactly three fraction digits, e.g. <c>2026-12-15T13:05:43.940Z</c>.
/// Straumur answers 400 "Field [ExpiresAt] contains an unknown value" to fewer, and System.Text.Json
/// drops trailing zeros by default (<c>13:05:43.94Z</c>), which refused about one request in ten.
/// </summary>
internal sealed class StraumurDateTimeConverter : JsonConverter<DateTime>
{
    const string Format = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.GetDateTime();

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToUniversalTime().ToString(Format, CultureInfo.InvariantCulture));
}
