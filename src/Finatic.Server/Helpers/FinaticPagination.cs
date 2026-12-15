// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Finatic.Server.Client;
using Finatic.Server.Model;

namespace Finatic.Server
{
    public sealed partial class FinaticServerClient
    {
        internal readonly record struct Page<T>(IReadOnlyList<T> Rows, Dictionary<string, object>? Meta);

        private static Page<T> ToPage<TEnv, T>(string what, IApiResponse response, Func<TEnv?> ok,
            Func<TEnv, Dictionary<string, object>?> error, Func<TEnv, string?> traceId,
            Func<TEnv, List<T>?> data, Func<TEnv, Dictionary<string, object>?> meta) where TEnv : class
        {
            var envelope = Ensure(what, response, ok);
            var err = error(envelope);
            if (err != null) throw FinaticApiException.FromEnvelope(what, response.StatusCode, err, traceId(envelope), response.RawContent);
            return new Page<T>((IReadOnlyList<T>?)data(envelope) ?? Array.Empty<T>(), meta(envelope));
        }

        internal static bool MetaBool(Dictionary<string, object>? meta, string key) =>
            meta != null && meta.TryGetValue(key, out var v) && v switch
            {
                bool b => b,
                JsonElement e => e.ValueKind == JsonValueKind.True,
                _ => false,
            };

        internal static string? MetaString(Dictionary<string, object>? meta, string key) =>
            meta != null && meta.TryGetValue(key, out var v) ? v switch
            {
                string s => s,
                JsonElement e when e.ValueKind == JsonValueKind.String => e.GetString(),
                _ => null,
            } : null;

        internal static int? MetaInt(Dictionary<string, object>? meta, string key) =>
            meta != null && meta.TryGetValue(key, out var v) ? v switch
            {
                int i => i,
                long l => (int)l,
                JsonElement e when e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n) => n,
                _ => null,
            } : null;

        /// <summary>Follow meta.next_page_token while meta.has_more; a repeated token stops.</summary>
        internal static async IAsyncEnumerable<T> TokenPages<T>(Func<string?, CancellationToken, Task<Page<T>>> fetch,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            string? token = null;
            while (true)
            {
                var page = await fetch(token, cancellationToken).ConfigureAwait(false);
                foreach (var row in page.Rows) yield return row;
                var next = MetaString(page.Meta, "next_page_token");
                if (!MetaBool(page.Meta, "has_more") || string.IsNullOrEmpty(next) || next == token) yield break;
                token = next;
            }
        }

        /// <summary>Follow meta.next_offset while meta.has_more; a non-advancing offset stops.</summary>
        internal static async IAsyncEnumerable<T> OffsetPages<T>(Func<int, CancellationToken, Task<Page<T>>> fetch,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var offset = 0;
            while (true)
            {
                var page = await fetch(offset, cancellationToken).ConfigureAwait(false);
                foreach (var row in page.Rows) yield return row;
                var next = MetaInt(page.Meta, "next_offset");
                if (!MetaBool(page.Meta, "has_more") || next is not int n || n <= offset) yield break;
                offset = n;
            }
        }

        private static Option<int> Limit(int? limit) => limit is int l && l > 0 ? new Option<int>(l) : default;
        private static Option<string?> Token(string? token) => token != null ? new Option<string?>(token) : default;

        /// <summary>Every order of an account (page tokens).</summary>
        /// <example><code>await foreach (var order in client.IterateOrdersAsync(accountId)) Console.WriteLine(order.OrderId);</code></example>
        public IAsyncEnumerable<FDXBrokerOrder> IterateOrdersAsync(Guid accountId, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<FDXBrokerOrder>(async (token, ct) =>
            {
                var r = await Accounts.ListOrdersAsync(accountId, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXBrokerOrderListEnvelope, FDXBrokerOrder>("list orders", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => e.Success?.Meta);
            }, cancellationToken);

        /// <summary>Every position of an account (page tokens).</summary>
        public IAsyncEnumerable<FDXBrokerPosition> IteratePositionsAsync(Guid accountId, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<FDXBrokerPosition>(async (token, ct) =>
            {
                var r = await Accounts.ListPositionsAsync(accountId, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXBrokerPositionListEnvelope, FDXBrokerPosition>("list positions", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => e.Success?.Meta);
            }, cancellationToken);

        /// <summary>Every balance row of an account (page tokens).</summary>
        public IAsyncEnumerable<FDXV1Balance> IterateBalancesAsync(Guid accountId, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<FDXV1Balance>(async (token, ct) =>
            {
                var r = await Accounts.ListBalancesAsync(accountId, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXV1BalanceListEnvelope, FDXV1Balance>("list balances", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => e.Success?.Meta);
            }, cancellationToken);

        /// <summary>Every transaction of an account (page tokens).</summary>
        public IAsyncEnumerable<FDXV1Transaction> IterateTransactionsAsync(Guid accountId, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<FDXV1Transaction>(async (token, ct) =>
            {
                var r = await Accounts.ListTransactionsAsync(accountId, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXV1TransactionListEnvelope, FDXV1Transaction>("list transactions", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => e.Success?.Meta);
            }, cancellationToken);

        /// <summary>Every row of an account resource (GET /api/v1/accounts/{accountId}/{resource}).</summary>
        public IAsyncEnumerable<Dictionary<string, object>> IterateAccountResourceAsync(Guid accountId, string resource, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<Dictionary<string, object>>(async (token, ct) =>
            {
                var r = await Accounts.GetAccountResourceAsync(accountId, resource, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ObjectPage("list " + resource, r, r.Ok);
            }, cancellationToken);

        /// <summary>Every fill of an order (offset paging, limit &lt;= 1000).</summary>
        public IAsyncEnumerable<FDXBrokerOrderFill> IterateOrderFillsAsync(Guid accountId, string orderId, int? limit = null, CancellationToken cancellationToken = default) =>
            OffsetPages<FDXBrokerOrderFill>(async (offset, ct) =>
            {
                var r = await Accounts.ListOrderFillsAsync(accountId, orderId, limit: Limit(limit),
                    offset: offset > 0 ? new Option<int>(offset) : default, cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXBrokerOrderFillListEnvelope, FDXBrokerOrderFill>("list fills", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => e.Success?.Meta);
            }, cancellationToken);

        private static Page<Dictionary<string, object>> ObjectPage(string what, IApiResponse response, Func<ObjectListEnvelope?> ok) =>
            ToPage<ObjectListEnvelope, Dictionary<string, object>>(what, response, ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => e.Success?.Meta);
    }
}
