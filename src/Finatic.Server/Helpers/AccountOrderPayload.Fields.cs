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
        /// or a decimal string; a <see cref="double"/> or <see cref="float"/> is rejected because a binary float
        /// cannot hold a decimal price (<c>0.1 + 0.2</c> would be sent as <c>0.30000000000000004</c>).
        /// </summary>
        /// <exception cref="ArgumentException">A field value is a <see cref="double"/> or <see cref="float"/>.</exception>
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
                    throw new ArgumentException($"Field '{name}' is a binary float; pass a decimal (187.25m) or a decimal string (\"187.25\").", nameof(fields));
                payload.AdditionalProperties[name] = value is JsonElement element ? element.Clone() : JsonSerializer.SerializeToElement(value);
            }
            return payload;
        }
    }
}
