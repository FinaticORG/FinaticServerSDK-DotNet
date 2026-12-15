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
        /// </summary>
        /// <example><code>
        /// AccountOrderPayload.FromFields(new Dictionary&lt;string, object?&gt;
        /// {
        ///     ["symbol"] = "AAPL", ["assetType"] = "equity", ["orderType"] = "market",
        ///     ["action"] = "buy", ["orderQty"] = 1, ["timeInForce"] = "day",
        /// });
        /// </code></example>
        public static AccountOrderPayload FromFields(IEnumerable<KeyValuePair<string, object?>> fields)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            var payload = new AccountOrderPayload();
            foreach (var (name, value) in fields)
                payload.AdditionalProperties[name] = value is JsonElement element ? element.Clone() : JsonSerializer.SerializeToElement(value);
            return payload;
        }
    }
}
