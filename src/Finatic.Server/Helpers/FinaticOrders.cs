// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Finatic.Server.Client;
using Finatic.Server.Model;

namespace Finatic.Server
{
    public sealed partial class FinaticServerClient
    {
        /// <summary>
        /// Place an order. <paramref name="order"/> is the broker-specific payload
        /// (see <c>GetOrderSchemasAsync</c>); provider fields are sent as given.
        /// <paramref name="idempotencyKey"/> is required, so a retried call never
        /// places a second order.
        /// </summary>
        public Task<FDXBrokerOrderCommandResult> PlaceOrderAsync(Guid accountId, IEnumerable<KeyValuePair<string, object?>> order,
            string idempotencyKey, string? broker = null, CancellationToken cancellationToken = default) =>
            PlaceOrderAsync(accountId, AccountOrderPayload.FromFields(order), idempotencyKey, broker, cancellationToken);

        /// <summary>Place an order from an <see cref="AccountOrderPayload"/>.</summary>
        public async Task<FDXBrokerOrderCommandResult> PlaceOrderAsync(Guid accountId, AccountOrderPayload order,
            string idempotencyKey, string? broker = null, CancellationToken cancellationToken = default)
        {
            var response = await Accounts.PlaceOrderAsync(accountId, RequireKey(idempotencyKey), Command(order, broker),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return CommandResult("place order", response, response.Ok);
        }

        /// <summary>Modify an order (broker-specific fields; idempotency key required).</summary>
        public Task<FDXBrokerOrderCommandResult> ModifyOrderAsync(Guid accountId, string orderId, IEnumerable<KeyValuePair<string, object?>> order,
            string idempotencyKey, string? broker = null, CancellationToken cancellationToken = default) =>
            ModifyOrderAsync(accountId, orderId, AccountOrderPayload.FromFields(order), idempotencyKey, broker, cancellationToken);

        /// <summary>Modify an order from an <see cref="AccountOrderPayload"/>.</summary>
        public async Task<FDXBrokerOrderCommandResult> ModifyOrderAsync(Guid accountId, string orderId, AccountOrderPayload order,
            string idempotencyKey, string? broker = null, CancellationToken cancellationToken = default)
        {
            var response = await Accounts.ModifyOrderAsync(accountId, orderId, RequireKey(idempotencyKey), Command(order, broker),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return CommandResult("modify order", response, response.Ok);
        }

        /// <summary>Cancel an order (idempotency key required, so a retried cancel is safe).</summary>
        public async Task<FDXBrokerOrderCommandResult> CancelOrderAsync(Guid accountId, string orderId, string idempotencyKey,
            string? broker = null, CancellationToken cancellationToken = default)
        {
            var response = await Accounts.CancelOrderAsync(accountId, orderId, RequireKey(idempotencyKey),
                broker != null ? new Option<string?>(broker) : default, cancellationToken: cancellationToken).ConfigureAwait(false);
            return CommandResult("cancel order", response, response.Ok);
        }

        /// <summary>A fresh random key for <c>Idempotency-Key</c>. Store it with the order intent so a retry reuses it.</summary>
        public static string NewIdempotencyKey() => Guid.NewGuid().ToString("N");

        private static string RequireKey(string idempotencyKey) =>
            string.IsNullOrWhiteSpace(idempotencyKey)
                ? throw new ArgumentException("an Idempotency-Key is required for order commands", nameof(idempotencyKey))
                : idempotencyKey;

        private static AccountOrderCommandRequest Command(AccountOrderPayload order, string? broker) =>
            new(PrepareOrderFields(order ?? throw new ArgumentNullException(nameof(order))), broker != null ? new Option<string?>(broker) : default);

        /// <summary>Canonical lowercase asset types the order API accepts (the wire contract).</summary>
        public static readonly IReadOnlyList<string> OrderAssetTypes = new[]
        {
            "equity", "equity_option", "crypto", "future", "future_option", "forex", "bond", "cfd", "event_contract",
        };

        private static readonly Dictionary<string, string> OrderAssetTypeAliases = new(StringComparer.Ordinal)
        {
            ["EQUITY"] = "equity", ["OPTION"] = "equity_option", ["CRYPTO"] = "crypto", ["FOREX"] = "forex",
            ["FUTURE"] = "future", ["FUTURE_OPTION"] = "future_option", ["BOND"] = "bond", ["CFD"] = "cfd",
            ["EVENT_CONTRACT"] = "event_contract",
        };

        /// <summary>
        /// The canonical wire asset type for a canonical value or a deprecated uppercase alias
        /// (<c>OPTION</c> becomes <c>equity_option</c>), or null when unknown.
        /// </summary>
        public static string? ToOrderAssetTypeWire(string? value)
        {
            if (value == null) return null;
            var trimmed = value.Trim();
            if (OrderAssetTypeAliases.TryGetValue(trimmed.ToUpperInvariant(), out var alias)) return alias;
            var lower = trimmed.ToLowerInvariant();
            return OrderAssetTypes.Contains(lower) ? lower : null;
        }

        /// <summary>
        /// Known <c>assetType</c>/<c>asset_type</c> values are rewritten (in the payload) to the lowercase wire
        /// value; unknown values pass through and the API decides. An Event Contract order needs
        /// <c>positionEffect</c> <c>open</c> or <c>close</c> and fails here, before any request.
        /// </summary>
        private static AccountOrderPayload PrepareOrderFields(AccountOrderPayload order)
        {
            var fields = order.AdditionalProperties;
            foreach (var key in new[] { "assetType", "asset_type" })
            {
                if (fields.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String && ToOrderAssetTypeWire(v.GetString()) is string wire)
                    fields[key] = JsonSerializer.SerializeToElement(wire);
            }
            var assetKey = fields.ContainsKey("assetType") ? "assetType" : "asset_type";
            if (fields.TryGetValue(assetKey, out var asset) && asset.ValueKind == JsonValueKind.String && asset.GetString() == "event_contract")
            {
                var effectKey = fields.ContainsKey("positionEffect") ? "positionEffect" : "position_effect";
                var effect = fields.TryGetValue(effectKey, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()!.Trim().ToLowerInvariant() : "";
                if (effect != "open" && effect != "close")
                    throw new ArgumentException("Event Contract orders require positionEffect \"open\" or \"close\"; no request was sent.", nameof(order));
                fields[effectKey] = JsonSerializer.SerializeToElement(effect);
            }
            return order;
        }

        private static FDXBrokerOrderCommandResult CommandResult(string what, IApiResponse response, Func<FDXBrokerOrderCommandResultEnvelope?> ok)
        {
            var envelope = Ensure(what, response, ok);
            if (envelope.Error != null)
                throw FinaticApiException.FromEnvelope(what, response.StatusCode, envelope.Error, envelope.TraceId, response.RawContent);
            return envelope.Success?.Data
                ?? throw new FinaticApiException(what, response.StatusCode, "invalid_response", "no command result", envelope.TraceId, response.RawContent);
        }
    }
}
