// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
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
            new(order ?? throw new ArgumentNullException(nameof(order)), broker != null ? new Option<string?>(broker) : default);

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
