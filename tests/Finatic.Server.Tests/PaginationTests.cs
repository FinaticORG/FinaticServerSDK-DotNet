using Xunit;

namespace Finatic.Server.Tests;

public class PaginationTests
{
    private static readonly string Base = $"/api/v1/accounts/{ClientTests.Account}";

    private static object Order(string id) => new { orderId = id, accountId = ClientTests.Account.ToString(), status = "filled" };

    private static object Fill(string id) => new
    {
        fillId = id, orderId = "ord_1", securityId = "AAPL", securityIdType = "ticker", assetType = "equity",
        side = "buy", quantity = "1", price = "10", executedAt = "2026-12-12T15:00:00Z",
    };

    private static FinaticServerClient Client(Dictionary<string, FakeHttp.Route> routes)
    {
        var client = ClientTests.Client(new FakeHttp(routes));
        client.SetSession("sess_1");
        return client;
    }

    [Fact]
    public async Task OrdersFollowPageToken()
    {
        var tokens = new List<string>();
        using var client = Client(new()
        {
            [$"GET {Base}/orders"] = (r, _) =>
            {
                var token = FakeHttp.Query(r).GetValueOrDefault("pageToken", "");
                tokens.Add(token);
                return token switch
                {
                    "" => (200, FakeHttp.Envelope(new[] { Order("o1"), Order("o2") }, new { limit = 2, has_more = true, next_page_token = "p2" })),
                    "p2" => (200, FakeHttp.Envelope(new[] { Order("o3") }, new { limit = 2, has_more = false })),
                    _ => (500, "{}"),
                };
            },
        });
        var ids = new List<string>();
        await foreach (var order in client.IterateOrdersAsync(ClientTests.Account, 2)) ids.Add(order.OrderId);
        Assert.Equal(new[] { "o1", "o2", "o3" }, ids);
        Assert.Equal(new[] { "", "p2" }, tokens);
    }

    [Fact]
    public async Task ThrowsOnRepeatedToken()
    {
        var calls = 0;
        using var client = Client(new()
        {
            [$"GET {Base}/transactions"] = (_, _) =>
            {
                calls++;
                return (200, FakeHttp.Envelope(new[] { new { accountId = "a", id = "t", status = "POSTED", transactionAmount = 1.5, transactionDate = "2026-12-01T00:00:00Z", transactionType = "BUY", unitCode = "USD" } }, new { limit = 2, has_more = true, next_page_token = "same" }));
            },
        });
        var n = 0;
        await Assert.ThrowsAsync<FinaticPaginationException>(async () =>
        {
            await foreach (var _ in client.IterateTransactionsAsync(ClientTests.Account)) n++;
        });
        Assert.Equal(2, calls);
        Assert.Equal(2, n);
    }

    [Fact]
    public async Task FillsFollowOffset()
    {
        var offsets = new List<string>();
        using var client = Client(new()
        {
            [$"GET {Base}/orders/ord_1/fills"] = (r, _) =>
            {
                var offset = FakeHttp.Query(r).GetValueOrDefault("offset", "");
                offsets.Add(offset);
                return offset is "" or "0"
                    ? (200, FakeHttp.Envelope(new[] { Fill("f1"), Fill("f2") }, new { limit = 2, has_more = true, next_offset = 2 }))
                    : (200, FakeHttp.Envelope(new[] { Fill("f3") }, new { limit = 2, has_more = false }));
            },
        });
        var n = 0;
        await foreach (var _ in client.IterateOrderFillsAsync(ClientTests.Account, "ord_1", 2)) n++;
        Assert.Equal(3, n);
        Assert.Equal("2", offsets[^1]);
        Assert.Equal(2, offsets.Count);
    }

    [Fact]
    public async Task ApiErrorSurfacesAndEarlyBreakStops()
    {
        var balanceCalls = 0;
        using var client = Client(new()
        {
            [$"GET {Base}/positions"] = (_, _) => (403, """{"error":{"message":"no grant","code":"forbidden"},"trace_id":"t"}"""),
            [$"GET {Base}/balances"] = (_, _) =>
            {
                balanceCalls++;
                return (200, FakeHttp.Envelope(new[] { new { accountId = "a", balanceId = "1", balanceType = "CASH" }, new { accountId = "a", balanceId = "2", balanceType = "CASH" } }, new { limit = 2, has_more = true, next_page_token = "n" }));
            },
        });
        var e = await Assert.ThrowsAsync<FinaticApiException>(async () =>
        {
            await foreach (var _ in client.IteratePositionsAsync(ClientTests.Account)) { }
        });
        Assert.Equal("forbidden", e.Code);
        await foreach (var _ in client.IterateBalancesAsync(ClientTests.Account)) break;
        Assert.Equal(1, balanceCalls);
    }
}

public class PrimitiveUnionTests
{
    [Fact]
    public async Task ScalarUnionsRoundTrip()
    {
        var position = new
        {
            accountId = ClientTests.Account.ToString(), connectionId = "c1", securityId = "AAPL", securityIdType = "ticker",
            assetType = "EQUITY", quantity = 10.5, marketValue = "1050.25",
        };
        using var client = ClientTests.Client(new FakeHttp(new()
        {
            [$"GET /api/v1/accounts/{ClientTests.Account}/positions"] = (_, _) => (200, FakeHttp.Envelope(new[] { position }, new { limit = 2, has_more = false })),
        }));
        client.SetSession("sess_1");
        Finatic.Server.Model.FDXBrokerPosition? got = null;
        await foreach (var p in client.IteratePositionsAsync(ClientTests.Account)) got = p;
        Assert.NotNull(got);
        Assert.Equal(10.5m, got!.Quantity.Decimal);
        Assert.Equal("ticker", got.SecurityIdType.String);
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new Finatic.Server.Client.HostConfiguration(services).ConfigureJsonOptions(PrimitiveUnionConverterFactory.Install);
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var json = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<Finatic.Server.Client.JsonSerializerOptionsProvider>(provider).Options;
        Assert.Equal("\"ticker\"", System.Text.Json.JsonSerializer.Serialize(got.SecurityIdType, json));
        Assert.Equal("10.5", System.Text.Json.JsonSerializer.Serialize(got.Quantity, json));
    }

    private static FinaticPage<int> P(int[] rows, object? meta) =>
        new(rows, meta == null ? null : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(System.Text.Json.JsonSerializer.Serialize(meta)));

    [Fact]
    public async Task GenericHelperTokenMode()
    {
        var seen = new List<string?>();
        var rows = new List<int>();
        await foreach (var n in FinaticPagination.PaginateAsync<int>((req, _) =>
        {
            seen.Add(req.PageToken);
            return Task.FromResult(req.PageToken == null ? P(new[] { 1, 2 }, new { has_more = true, next_page_token = "b" }) : P(new[] { 3 }, new { has_more = false }));
        })) rows.Add(n);
        Assert.Equal(new[] { 1, 2, 3 }, rows);
        Assert.Equal(new string?[] { null, "b" }, seen);
    }

    [Fact]
    public async Task GenericHelperOffsetModeAndStalledOffset()
    {
        var offsets = new List<int>();
        var rows = new List<int>();
        await Assert.ThrowsAsync<FinaticPaginationException>(async () =>
        {
            await foreach (var n in FinaticPagination.PaginateAsync<int>((req, _) =>
            {
                offsets.Add(req.Offset);
                return Task.FromResult(req.Offset == 0 ? P(new[] { 1 }, new { has_more = true, next_offset = 1 }) : P(new[] { 2 }, new { has_more = true, next_offset = 1 }));
            })) rows.Add(n);
        });
        Assert.Equal(new[] { 1, 2 }, rows);
        Assert.Equal(new[] { 0, 1 }, offsets);
    }

    [Fact]
    public async Task GenericHelperThrowsOnRepeatedMissingOrLoopingTokenAndPropagatesErrors()
    {
        async Task<List<int>> RowsUntilError(Func<FinaticPageRequest, int, object> meta)
        {
            var calls = 0;
            var rows = new List<int>();
            await Assert.ThrowsAsync<FinaticPaginationException>(async () =>
            {
                await foreach (var n in FinaticPagination.PaginateAsync<int>((req, _) =>
                {
                    calls++;
                    return Task.FromResult(P(new[] { calls }, meta(req, calls)));
                })) rows.Add(n);
            });
            return rows;
        }
        Assert.Equal(new[] { 1, 2 }, await RowsUntilError((_, _) => new { has_more = true, next_page_token = "same" }));
        var loop = new[] { "a", "b", "a" };
        Assert.Equal(new[] { 1, 2, 3 }, await RowsUntilError((_, c) => new { has_more = true, next_page_token = loop[c - 1] }));
        Assert.Equal(new[] { 1 }, await RowsUntilError((_, _) => new { has_more = true }));
        Assert.Equal(new[] { 1 }, await RowsUntilError((_, _) => new { has_more = true, next_page_token = "" }));

        await Assert.ThrowsAsync<FinaticApiException>(async () =>
        {
            await foreach (var _ in FinaticPagination.PaginateAsync<int>((req, _) =>
                req.PageToken == null
                    ? Task.FromResult(P(new[] { 1 }, new { has_more = true, next_page_token = "x" }))
                    : throw FinaticApiException.Parse("list", System.Net.HttpStatusCode.BadGateway, "{}", null))) { }
        });
    }
}
