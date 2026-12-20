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

        /// <summary>
        /// A native <see cref="double"/> as exact decimal text (decimal rule, Floats): the shortest round-trip digits
        /// in plain positional notation (<c>0.1</c> is <c>"0.1"</c>, never its binary expansion; <c>1e-7</c> is
        /// <c>"0.0000001"</c>; <c>5.0</c> is <c>"5"</c>). Throws <see cref="ArgumentException"/> for NaN and infinity.
        /// </summary>
        public static string FromDouble(double value) =>
            Positional(double.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) : throw NotFinite(value));

        /// <summary>A native <see cref="float"/> as exact decimal text; same rule as <see cref="FromDouble"/>, on the float's own shortest digits.</summary>
        public static string FromFloat(float value) =>
            Positional(float.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) : throw NotFinite(value));

        private static ArgumentException NotFinite(double value) => new ArgumentException($"{value} is not a finite decimal amount.");

        private static string Positional(string text)
        {
            var negative = text.StartsWith("-", StringComparison.Ordinal);
            if (negative) text = text.Substring(1);
            var exp = 0;
            var e = text.IndexOfAny(new[] { 'E', 'e' });
            if (e >= 0)
            {
                exp = int.Parse(text.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                text = text.Substring(0, e);
            }
            var dot = text.IndexOf('.');
            var digits = dot < 0 ? text : text.Remove(dot, 1);
            var point = (dot < 0 ? text.Length : dot) + exp;
            string whole, frac;
            if (point <= 0) { whole = "0"; frac = new string('0', -point) + digits; }
            else if (point >= digits.Length) { whole = digits + new string('0', point - digits.Length); frac = ""; }
            else { whole = digits.Substring(0, point); frac = digits.Substring(point); }
            whole = whole.TrimStart('0');
            if (whole.Length == 0) whole = "0";
            frac = frac.TrimEnd('0');
            var body = frac.Length == 0 ? whole : whole + "." + frac;
            return negative && body != "0" ? "-" + body : body;
        }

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
