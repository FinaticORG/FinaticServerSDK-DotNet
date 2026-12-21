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
        /// <summary>
        /// Turn one generated list response into a <see cref="FinaticPage{T}"/>: rows from
        /// <c>success.data</c>, meta from <c>success.meta</c>. Throws <see cref="FinaticApiException"/>
        /// on a failed status or an error envelope. Use it inside the closure you give to
        /// <see cref="FinaticPagination.PaginateAsync{T}"/>.
        /// </summary>
        public static FinaticPage<T> ToPage<TEnv, T>(string what, IApiResponse response, Func<TEnv?> ok,
            Func<TEnv, Dictionary<string, object>?> error, Func<TEnv, string?> traceId,
            Func<TEnv, List<T>?> data, Func<TEnv, Dictionary<string, object>?> meta) where TEnv : class
        {
            var envelope = Ensure(what, response, ok);
            var err = error(envelope);
            if (err != null) throw FinaticApiException.FromEnvelope(what, response.StatusCode, err, traceId(envelope), response.RawContent);
            return new FinaticPage<T>((IReadOnlyList<T>?)data(envelope) ?? Array.Empty<T>(), meta(envelope));
        }

        /// <summary>The typed <c>success.meta</c> of a generated list response as the map a <see cref="FinaticPage{T}"/> carries.</summary>
        public static Dictionary<string, object>? MetaOf(PageMeta? meta)
        {
            if (meta == null) return null;
            var map = new Dictionary<string, object> { ["has_more"] = meta.HasMore, ["limit"] = meta.Limit };
            if (meta.NextPageToken is string token) map["next_page_token"] = token;
            if (meta.NextOffset is int next) map["next_offset"] = next;
            if (meta.Offset is int offset) map["offset"] = offset;
            if (meta.Cursor is string cursor) map["cursor"] = cursor;
            if (meta.SyncBatchId is string batch) map["sync_batch_id"] = batch;
            return map;
        }

        internal static IAsyncEnumerable<T> TokenPages<T>(Func<string?, CancellationToken, Task<FinaticPage<T>>> fetch, CancellationToken cancellationToken = default) =>
            FinaticPagination.PaginateAsync<T>((request, ct) => fetch(request.PageToken, ct), cancellationToken);

        internal static IAsyncEnumerable<T> OffsetPages<T>(Func<int, CancellationToken, Task<FinaticPage<T>>> fetch, CancellationToken cancellationToken = default) =>
            FinaticPagination.PaginateAsync<T>((request, ct) => fetch(request.Offset, ct), cancellationToken);

        private static Option<int> Limit(int? limit) => limit is int l && l > 0 ? new Option<int>(l) : default;
        private static Option<string?> Token(string? token) => token != null ? new Option<string?>(token) : default;

        /// <summary>Every order of an account (page tokens).</summary>
        /// <example><code>await foreach (var order in client.IterateOrdersAsync(accountId)) Console.WriteLine(order.OrderId);</code></example>
        public IAsyncEnumerable<FDXBrokerOrder> IterateOrdersAsync(Guid accountId, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<FDXBrokerOrder>(async (token, ct) =>
            {
                var r = await Accounts.ListOrdersAsync(accountId, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXBrokerOrderListEnvelope, FDXBrokerOrder>("list orders", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => MetaOf(e.Success?.Meta));
            }, cancellationToken);

        /// <summary>Every position of an account (page tokens).</summary>
        public IAsyncEnumerable<FDXBrokerPosition> IteratePositionsAsync(Guid accountId, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<FDXBrokerPosition>(async (token, ct) =>
            {
                var r = await Accounts.ListPositionsAsync(accountId, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXBrokerPositionListEnvelope, FDXBrokerPosition>("list positions", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => MetaOf(e.Success?.Meta));
            }, cancellationToken);

        /// <summary>Every balance row of an account (page tokens).</summary>
        public IAsyncEnumerable<FDXV1Balance> IterateBalancesAsync(Guid accountId, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<FDXV1Balance>(async (token, ct) =>
            {
                var r = await Accounts.ListBalancesAsync(accountId, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXV1BalanceListEnvelope, FDXV1Balance>("list balances", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => MetaOf(e.Success?.Meta));
            }, cancellationToken);

        /// <summary>Every transaction of an account (page tokens).</summary>
        public IAsyncEnumerable<FDXV1Transaction> IterateTransactionsAsync(Guid accountId, int? limit = null, CancellationToken cancellationToken = default) =>
            TokenPages<FDXV1Transaction>(async (token, ct) =>
            {
                var r = await Accounts.ListTransactionsAsync(accountId, limit: Limit(limit), pageToken: Token(token), cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXV1TransactionListEnvelope, FDXV1Transaction>("list transactions", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => MetaOf(e.Success?.Meta));
            }, cancellationToken);

        /// <summary>Every fill of an order (offset paging, limit &lt;= 1000).</summary>
        public IAsyncEnumerable<FDXBrokerOrderFill> IterateOrderFillsAsync(Guid accountId, string orderId, int? limit = null, CancellationToken cancellationToken = default) =>
            OffsetPages<FDXBrokerOrderFill>(async (offset, ct) =>
            {
                var r = await Accounts.ListOrderFillsAsync(accountId, orderId, limit: Limit(limit),
                    offset: offset > 0 ? new Option<int>(offset) : default, cancellationToken: ct).ConfigureAwait(false);
                return ToPage<FDXBrokerOrderFillListEnvelope, FDXBrokerOrderFill>("list fills", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => MetaOf(e.Success?.Meta));
            }, cancellationToken);
    }
}

namespace Finatic.Server
{
    /// <summary>One fetched page: the rows and the response <c>meta</c>.</summary>
    public sealed record FinaticPage<T>(IReadOnlyList<T> Rows, Dictionary<string, object>? Meta);

    /// <summary>What to fetch next: <see cref="PageToken"/> (null first) in token mode, <see cref="Offset"/> (0 first) in offset mode.</summary>
    public readonly record struct FinaticPageRequest(string? PageToken, int Offset);

    /// <summary>
    /// The API said more pages exist (<c>has_more</c>) but gave no usable cursor: the next page token
    /// or offset is missing, empty, already used, or does not advance. Rows already yielded are valid;
    /// the listing is incomplete.
    /// </summary>
    public sealed class FinaticPaginationException : InvalidOperationException
    {
        /// <summary>The error code shared by every Finatic SDK for a stalled cursor.</summary>
        public const string StalledCode = "PAGINATION_STALLED";

        /// <summary>Always <see cref="StalledCode"/> (<c>PAGINATION_STALLED</c>).</summary>
        public string Code => StalledCode;

        /// <summary>Create the error.</summary>
        public FinaticPaginationException(string message) : base(message) { }
    }

    /// <summary>Generic auto-pagination over any generated list call.</summary>
    public static class FinaticPagination
    {
        /// <summary>
        /// Yield every row lazily. <paramref name="fetch"/> fetches one page for the request (send
        /// <c>page_token</c> or <c>offset</c> as your endpoint takes) and returns it via
        /// <see cref="FinaticServerClient.ToPage{TEnv, T}"/>. Follows <c>meta.next_page_token</c> or
        /// <c>meta.next_offset</c> while <c>meta.has_more</c>. A failed page throws <see cref="FinaticApiException"/>;
        /// <c>has_more</c> with a missing, empty or already used token and no advancing offset throws
        /// <see cref="FinaticPaginationException"/> after the rows already fetched, instead of ending silently.
        /// </summary>
        public static async IAsyncEnumerable<T> PaginateAsync<T>(Func<FinaticPageRequest, CancellationToken, Task<FinaticPage<T>>> fetch,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            string? token = null;
            var offset = 0;
            var usedTokens = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                var page = await fetch(new FinaticPageRequest(token, offset), cancellationToken).ConfigureAwait(false);
                foreach (var row in page.Rows) yield return row;
                if (!MetaBool(page.Meta, "has_more")) yield break;
                var nextToken = MetaString(page.Meta, "next_page_token");
                if (!string.IsNullOrEmpty(nextToken))
                {
                    if (!usedTokens.Add(nextToken))
                        throw new FinaticPaginationException("finatic: the API reported more rows (has_more) but next_page_token was already used; the listing is incomplete");
                    token = nextToken;
                    continue;
                }
                if (MetaInt(page.Meta, "next_offset") is int next && next > offset) offset = next;
                else throw new FinaticPaginationException("finatic: the API reported more rows (has_more) but gave no usable next_page_token or advancing next_offset; the listing is incomplete");
            }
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
    }
}
