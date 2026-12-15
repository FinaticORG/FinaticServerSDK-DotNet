using System.Text.Json;
using Finatic.Server.Model;
using Xunit;

namespace Finatic.Server.Tests;

public class OrderTests
{
    private static readonly string Orders = $"/api/v1/accounts/{ClientTests.Account}/orders";

    private static string Result(string action) => FakeHttp.Envelope(new
    {
        accepted = true,
        action,
        order = new { orderId = "ord_1", accountId = ClientTests.Account.ToString(), status = "NEW", brokerSpecificFlag = "kept" },
    });

    private static Dictionary<string, object?> Fields() => new()
    {
        ["symbol"] = "AAPL",
        ["quantity"] = 1.5,
        ["side"] = "BUY",
        ["orderType"] = "LIMIT",
        ["limitPrice"] = "187.25",
        ["timeInForce"] = "day",
        ["finaticInstrumentId"] = "finatic:equity:AAPL",
        ["acmeRoutingHint"] = new Dictionary<string, object?> { ["venue"] = "IEX", ["allOrNone"] = true }, // unknown provider field
    };

    private static void AssertBody(string? body, string expectedBroker)
    {
        Assert.NotNull(body);
        using var doc = JsonDocument.Parse(body!);
        var order = doc.RootElement.GetProperty("order");
        Assert.Equal("AAPL", order.GetProperty("symbol").GetString());
        Assert.Equal(1.5, order.GetProperty("quantity").GetDouble());
        Assert.Equal("BUY", order.GetProperty("side").GetString());
        Assert.Equal("LIMIT", order.GetProperty("orderType").GetString());
        Assert.Equal("187.25", order.GetProperty("limitPrice").GetString());
        Assert.Equal("day", order.GetProperty("timeInForce").GetString());
        Assert.Equal("finatic:equity:AAPL", order.GetProperty("finaticInstrumentId").GetString());
        Assert.Equal("IEX", order.GetProperty("acmeRoutingHint").GetProperty("venue").GetString());
        Assert.True(order.GetProperty("acmeRoutingHint").GetProperty("allOrNone").GetBoolean());
        Assert.Equal(expectedBroker, doc.RootElement.GetProperty("broker").GetString());
    }

    [Fact]
    public async Task PlaceOrderBodyCarriesAllFields()
    {
        var http = new FakeHttp(new() { [$"POST {Orders}"] = (_, _) => (200, Result("PLACE")) });
        using var client = ClientTests.Client(http);
        client.SetSession("sess_1");
        var result = await client.PlaceOrderAsync(ClientTests.Account, Fields(), "partner-order-123", broker: "alpaca");
        Assert.True(result.Accepted);
        Assert.Equal("ord_1", result.Order.OrderId);
        Assert.Equal("kept", result.Order.AdditionalProperties["brokerSpecificFlag"].GetString());
        var (request, body) = http.Seen.Single();
        Assert.Equal("partner-order-123", FakeHttp.Header(request, "Idempotency-Key"));
        AssertBody(body, "alpaca");
    }

    [Fact]
    public async Task ModifyOrderBodyCarriesAllFields()
    {
        var http = new FakeHttp(new() { [$"PATCH {Orders}/ord_1"] = (_, _) => (200, Result("MODIFY")) });
        using var client = ClientTests.Client(http);
        client.SetSession("sess_1");
        await client.ModifyOrderAsync(ClientTests.Account, "ord_1", Fields(), "partner-modify-1", broker: "alpaca");
        var (request, body) = http.Seen.Single();
        Assert.Equal("partner-modify-1", FakeHttp.Header(request, "Idempotency-Key"));
        AssertBody(body, "alpaca");
    }

    [Fact]
    public async Task GeneratedPlaceOrderAlsoSendsProviderFields()
    {
        var http = new FakeHttp(new() { [$"POST {Orders}"] = (_, _) => (200, Result("PLACE")) });
        using var client = ClientTests.Client(http);
        client.SetSession("sess_1");
        var payload = AccountOrderPayload.FromFields(Fields());
        var response = await client.Accounts.PlaceOrderAsync(ClientTests.Account, "k1",
            new AccountOrderCommandRequest(payload, new Finatic.Server.Client.Option<string?>("alpaca")));
        Assert.True(response.IsOk);
        AssertBody(http.Seen.Single().Body, "alpaca");
    }

    [Fact]
    public async Task OrderCommandsRequireIdempotencyKey()
    {
        using var client = ClientTests.Client(new FakeHttp(new()));
        await Assert.ThrowsAsync<ArgumentException>(() => client.PlaceOrderAsync(ClientTests.Account, Fields(), " "));
    }

    [Fact]
    public async Task OrderErrorEnvelopeThrows()
    {
        var http = new FakeHttp(new() { [$"POST {Orders}"] = (_, _) => (422, """{"error":{"message":"bad side","code":"validation_error"},"trace_id":"t"}""") });
        using var client = ClientTests.Client(http);
        client.SetSession("sess_1");
        var e = await Assert.ThrowsAsync<FinaticApiException>(() => client.PlaceOrderAsync(ClientTests.Account, Fields(), "k"));
        Assert.Equal("validation_error", e.Code);
    }

    [Fact]
    public async Task CancelOrderSendsAndRequiresKey()
    {
        var http = new FakeHttp(new() { [$"DELETE {Orders}/ord_1"] = (_, _) => (200, Result("CANCEL")) });
        using var client = ClientTests.Client(http);
        client.SetSession("sess_1");
        await Assert.ThrowsAsync<ArgumentException>(() => client.CancelOrderAsync(ClientTests.Account, "ord_1", ""));
        Assert.Empty(http.Seen);
        await client.CancelOrderAsync(ClientTests.Account, "ord_1", "cancel-1", broker: "alpaca");
        Assert.Equal("cancel-1", FakeHttp.Header(http.Seen.Single().Request, "Idempotency-Key"));
    }

    [Fact]
    public async Task KeyedOrderIsRetriedOn503()
    {
        var calls = 0;
        var http = new FakeHttp(new()
        {
            [$"POST {Orders}"] = (_, _) => ++calls == 1 ? (503, "{}") : (200, Result("PLACE")),
        });
        using var client = new FinaticServerClient("key_123", new FinaticClientOptions { BaseUrl = "https://api.test", PrimaryHandler = http, MaxRetries = 2 });
        client.SetSession("sess_1");
        var key = FinaticServerClient.NewIdempotencyKey();
        Assert.False(string.IsNullOrWhiteSpace(key));
        Assert.NotEqual(key, FinaticServerClient.NewIdempotencyKey());
        var result = await client.PlaceOrderAsync(ClientTests.Account, Fields(), key);
        Assert.True(result.Accepted);
        Assert.Equal(2, http.Seen.Count);
        Assert.All(http.Seen, s => Assert.Equal(key, FakeHttp.Header(s.Request, "Idempotency-Key")));
    }
}
