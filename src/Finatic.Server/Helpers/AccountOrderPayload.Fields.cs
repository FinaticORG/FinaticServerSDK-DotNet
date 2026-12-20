// Hand-written (not generated): partial of the generated AccountOrderPayload.
#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Finatic.Server.Model
{
    public partial class AccountOrderPayload
    {
        /// <summary>
        /// Build an order payload from broker-specific fields (fetch the shape from
        /// <c>GetOrderSchemasAsync</c>). Every field is sent as given, including
        /// provider-specific ones and <c>finaticInstrumentId</c>/<c>instrumentId</c>.
        /// Prices and quantities must be <see cref="decimal"/> (written as a JSON number with its exact digits)
        /// or a decimal string. A <see cref="double"/> or <see cref="float"/> is accepted for compatibility and sent
        /// as its shortest round-trip digits (<c>0.1</c> is sent as <c>0.1</c>, never its binary expansion), as an
        /// exact JSON number; see <see cref="FinaticDecimal.FromDouble"/>.
        /// </summary>
        /// <exception cref="ArgumentException">A field value is NaN or infinity.</exception>
        /// <example><code>
        /// AccountOrderPayload.FromFields(new Dictionary&lt;string, object?&gt;
        /// {
        ///     ["symbol"] = "AAPL", ["assetType"] = "equity", ["orderType"] = "market",
        ///     ["action"] = "buy", ["orderQty"] = 1m, ["limitPrice"] = 187.25m, ["timeInForce"] = "day",
        /// });
        /// </code></example>
        public static AccountOrderPayload FromFields(IEnumerable<KeyValuePair<string, object?>> fields)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            var payload = new AccountOrderPayload();
            foreach (var (name, value) in fields)
            {
                if (value is double or float)
                {
                    string text;
                    try { text = value is double d ? FinaticDecimal.FromDouble(d) : FinaticDecimal.FromFloat((float)value); }
                    catch (ArgumentException e) { throw new ArgumentException($"Field '{name}': {e.Message}", nameof(fields)); }
                    using var number = JsonDocument.Parse(text);
                    payload.AdditionalProperties[name] = number.RootElement.Clone();
                    continue;
                }
                payload.AdditionalProperties[name] = value is JsonElement element ? element.Clone() : JsonSerializer.SerializeToElement(value);
            }
            return payload;
        }
    }
}
