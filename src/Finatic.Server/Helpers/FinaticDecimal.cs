// Hand-written (not generated).
#nullable enable
using System;
using System.Globalization;
using System.Text.Json;

namespace Finatic.Server
{
    /// <summary>
    /// Decimal-preserving reads for money, price, quantity, balance, fee and rate values (COV15-04).
    /// Nothing here goes through a <see cref="double"/>: a JSON number or a JSON string is parsed
    /// straight from its text into <see cref="decimal"/>. Use these on the untyped paths:
    /// <see cref="WebhookEvent.Data"/>, <see cref="RealtimeMessage.Event"/> and any
    /// <see cref="JsonElement"/> from <c>AdditionalProperties</c>.
    /// </summary>
    public static class FinaticDecimal
    {
        private const NumberStyles Styles = NumberStyles.Float;

        /// <summary>Read a decimal from a JSON number or a JSON string. Throws <see cref="JsonException"/> for anything else.</summary>
        public static decimal Get(JsonElement element) =>
            TryGet(element, out var value) ? value : throw new JsonException($"Expected a decimal number or string, found {element.ValueKind}.");

        /// <summary>Read a decimal from a JSON number or a JSON string; false when the element is neither or does not fit a decimal.</summary>
        public static bool TryGet(JsonElement element, out decimal value)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Number:
                    return element.TryGetDecimal(out value);
                case JsonValueKind.String:
                    return decimal.TryParse(element.GetString(), Styles, CultureInfo.InvariantCulture, out value);
                default:
                    value = 0m;
                    return false;
            }
        }

        /// <summary>Read the named property of a JSON object as a decimal; null when it is absent or null.</summary>
        public static decimal? GetProperty(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? Get(v) : null;

        /// <summary>Used by the generated model converters: the reader is on a number or a string token.</summary>
        internal static decimal Read(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var text = reader.GetString();
                if (decimal.TryParse(text, Styles, CultureInfo.InvariantCulture, out var parsed)) return parsed;
                throw new JsonException($"'{text}' is not a decimal number.");
            }
            return reader.GetDecimal();
        }
    }
}
