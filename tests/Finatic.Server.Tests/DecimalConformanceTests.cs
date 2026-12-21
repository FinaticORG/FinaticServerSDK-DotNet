using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Finatic.Server.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Finatic.Server.Tests;

/// <summary>
/// COV15-04: the shared decimal vectors (conformance/decimal.json, a copy of FinaticORG/.github sdk-conformance)
/// run through every decode path the SDK has (REST models, webhook events, realtime events) and the order body
/// writer. Money never passes through a double. Never edit the JSON; fix the SDK instead.
/// </summary>
public class DecimalConformanceTests
{
    private static readonly JsonElement Vectors =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "conformance", "decimal.json"))).RootElement.Clone();

    public static IEnumerable<object[]> ParseCases() => Vectors.GetProperty("parse").EnumerateArray().Select((c, i) => new object[] { i, c.GetProperty("name").GetString()! });
    public static IEnumerable<object[]> SerializeCases() => Vectors.GetProperty("serialize").EnumerateArray().Select((c, i) => new object[] { i, c.GetProperty("name").GetString()! });

    private static decimal D(string s) => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>(field name, raw JSON text of the value, expected decimal) for one vector: single field, several fields, or a path.</summary>
    private static List<(string Field, string Raw, decimal Expect)> Targets(JsonElement c)
    {
        var json = JsonDocument.Parse(c.GetProperty("json").GetString()!).RootElement;
        var result = new List<(string, string, decimal)>();
        if (c.TryGetProperty("fields", out var fields))
            foreach (var f in fields.EnumerateObject()) result.Add((f.Name, json.GetProperty(f.Name).GetRawText(), D(f.Value.GetString()!)));
        else if (c.TryGetProperty("path", out var path))
        {
            var node = json;
            string last = "";
            foreach (var step in path.EnumerateArray())
            {
                if (step.ValueKind == JsonValueKind.Number) node = node[step.GetInt32()];
                else { last = step.GetString()!; node = node.GetProperty(last); }
            }
            result.Add((last, node.GetRawText(), D(c.GetProperty("expect").GetString()!)));
        }
        else
        {
            var name = c.GetProperty("field").GetString()!;
            result.Add((name, json.GetProperty(name).GetRawText(), D(c.GetProperty("expect").GetString()!)));
        }
        return result;
    }

    private static JsonSerializerOptions RestOptions()
    {
        var services = new ServiceCollection();
        new Finatic.Server.Client.HostConfiguration(services).ConfigureJsonOptions(FinaticJson.Install);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<Finatic.Server.Client.JsonSerializerOptionsProvider>().Options;
    }

    private const string Leg = "\"assetType\":\"equity\",\"legIndex\":0,\"securityId\":\"AAPL\",\"securityIdType\":\"ticker\",\"side\":\"buy\"";

    /// <summary>Decode the value through the generated REST model that carries the field.</summary>
    private static decimal? Rest(string field, string raw, JsonSerializerOptions o)
    {
        switch (field)
        {
            case "quantity": return JsonSerializer.Deserialize<FDXOrderLeg>($"{{{Leg},\"quantity\":{raw}}}", o)!.Quantity;
            case "limitPrice": return JsonSerializer.Deserialize<FDXOrderLeg>($"{{{Leg},\"quantity\":1,\"limitPrice\":{raw}}}", o)!.LimitPrice;
            case "stopPrice": return JsonSerializer.Deserialize<FDXOrderLeg>($"{{{Leg},\"quantity\":1,\"stopPrice\":{raw}}}", o)!.StopPrice;
            case "price":
                return JsonSerializer.Deserialize<OpenPosition>($"{{\"accountId\":\"a\",\"accountMode\":\"live\",\"notional\":false,\"symbol\":\"X\",\"assetClass\":null,\"quantity\":null,\"side\":null,\"unrealizedPl\":null,\"unrealizedPlSource\":\"broker\",\"value\":null,\"valueSource\":\"broker\",\"price\":{raw}}}", o)!.Price;
            case "commission":
                return JsonSerializer.Deserialize<FDXBrokerOrder>($"{{\"accountId\":\"a\",\"orderId\":\"o\",\"status\":\"filled\",\"commission\":{raw}}}", o)!.Commission;
            case "balance":
                return JsonSerializer.Deserialize<FDXV1Balance>($"{{\"accountId\":\"a\",\"balanceId\":\"b\",\"balanceType\":\"cash\",\"cashBalance\":{raw}}}", o)!.CashBalance;
            default: throw new ArgumentException(field);
        }
    }

    [Theory]
    [MemberData(nameof(ParseCases))]
    public void RestModelsKeepEveryDigit(int index, string name)
    {
        _ = name;
        var o = RestOptions();
        foreach (var (field, raw, expect) in Targets(Vectors.GetProperty("parse")[index]))
            Assert.Equal(expect, Rest(field, raw, o));
    }

    [Theory]
    [MemberData(nameof(ParseCases))]
    public void WebhookDataKeepsEveryDigit(int index, string name)
    {
        _ = name;
        var c = Vectors.GetProperty("parse")[index];
        const string secret = "whsec_test";
        var body = "{\"companyAccountId\":\"c\",\"createdAt\":\"2026-12-12T15:04:05Z\",\"environment\":\"live\",\"eventId\":\"evt_1\",\"eventType\":\"order.created\"," +
                   "\"resource\":{\"resourceId\":\"r\",\"resourceType\":\"order\"},\"data\":" + c.GetProperty("json").GetString() + "}";
        var sig = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        var ev = FinaticWebhooks.Verify(body, new Dictionary<string, string> { ["Finatic-Signature"] = sig }, secret, toleranceSeconds: 0);
        foreach (var (field, raw, expect) in Targets(c))
        {
            var node = ev.Data;
            if (c.TryGetProperty("path", out var path))
                foreach (var step in path.EnumerateArray()) node = step.ValueKind == JsonValueKind.Number ? node[step.GetInt32()] : node.GetProperty(step.GetString()!);
            else node = node.GetProperty(field);
            Assert.Equal(expect, FinaticDecimal.Get(node));
            Assert.Equal(expect, FinaticDecimal.Get(JsonDocument.Parse(raw).RootElement));
        }
    }

    private sealed class Socket : IRealtimeSocket
    {
        public Func<string, Task>? OnMessage { get; set; }
        public Action<int>? OnClose { get; set; }
        public Task ConnectAsync(Uri url, CancellationToken ct) => Task.CompletedTask;
        public Task SendAsync(string text) => Task.CompletedTask;
        public void Close(int code) { }
        public void Dispose() { }
    }

    [Theory]
    [MemberData(nameof(ParseCases))]
    public async Task RealtimeEventKeepsEveryDigit(int index, string name)
    {
        _ = name;
        var c = Vectors.GetProperty("parse")[index];
        var socket = new Socket();
        var client = new RealtimeClient(new RealtimeClientOptions
        {
            GetTicket = _ => Task.FromResult(new RealtimeTicket("tk", "wss://rt.test/ws")),
            SocketFactory = () => socket,
            Delay = (_, ct) => Task.Delay(Timeout.Infinite, ct),
            Random = () => 0.5,
        });
        var got = new List<RealtimeMessage>();
        client.Subscribe(null, null, m => got.Add(m));
        for (var i = 0; i < 400 && socket.OnMessage == null; i++) await Task.Delay(5);
        Assert.NotNull(socket.OnMessage);
        await socket.OnMessage!("{\"type\":\"ready\",\"latestSequence\":0,\"heartbeatSeconds\":30}");
        await socket.OnMessage!("{\"type\":\"event\",\"sequence\":1,\"subscriptionId\":\"s1\",\"event\":{\"eventId\":\"e1\",\"eventType\":\"order.created\",\"data\":" + c.GetProperty("json").GetString() + "}}");
        var message = Assert.Single(got);
        var data = message.Event.GetProperty("data");
        foreach (var (field, _, expect) in Targets(c))
        {
            var node = data;
            if (c.TryGetProperty("path", out var path))
                foreach (var step in path.EnumerateArray()) node = step.ValueKind == JsonValueKind.Number ? node[step.GetInt32()] : node.GetProperty(step.GetString()!);
            else node = node.GetProperty(field);
            Assert.Equal(expect, FinaticDecimal.Get(node));
        }
        client.Dispose();
    }

    [Theory]
    [MemberData(nameof(SerializeCases))]
    public void OrderBodyWritesTheExactDigits(int index, string name)
    {
        _ = name;
        var c = Vectors.GetProperty("serialize")[index];
        var value = D(c.GetProperty("value").GetString()!);
        var wire = c.GetProperty("expect_wire_number").GetString()!;
        var payload = AccountOrderPayload.FromFields(new Dictionary<string, object?> { ["symbol"] = "AAPL", ["limitPrice"] = value, ["orderQty"] = value }.ToList());
        var body = JsonSerializer.Serialize(payload, RestOptions());
        Assert.Contains($"\"limitPrice\":{wire}", body);
        Assert.Contains($"\"orderQty\":{wire}", body);
        using var again = JsonDocument.Parse(body);
        Assert.Equal(value, FinaticDecimal.Get(again.RootElement.GetProperty("limitPrice")));
        // The same value as a decimal string stays a string (an endpoint that takes strings).
        var asText = JsonSerializer.Serialize(AccountOrderPayload.FromFields(new Dictionary<string, object?> { ["limitPrice"] = c.GetProperty("value").GetString() }.ToList()), RestOptions());
        Assert.Contains($"\"limitPrice\":\"{c.GetProperty("value").GetString()}\"", asText);
    }

    public static IEnumerable<object[]> FloatCases() => Vectors.GetProperty("serialize_float").EnumerateArray().Select((c, i) => new object[] { i, c.GetProperty("name").GetString()! });

    [Theory]
    [MemberData(nameof(FloatCases))]
    public void OrderBodyWritesAFloatAsItsShortestDigits(int index, string name)
    {
        _ = name;
        var c = Vectors.GetProperty("serialize_float")[index];
        var d = double.Parse(c.GetProperty("double").GetString()!, CultureInfo.InvariantCulture);
        var wire = c.GetProperty("expect_wire_number").GetString()!;
        var body = JsonSerializer.Serialize(
            AccountOrderPayload.FromFields(new Dictionary<string, object?> { ["limitPrice"] = d, ["orderQty"] = d }.ToList()), RestOptions());
        Assert.Contains($"\"limitPrice\":{wire}", body);
        Assert.Contains($"\"orderQty\":{wire}", body);
    }

    [Fact]
    public void FloatInputKeepsTheShortestDigitsNotTheBinaryExpansion()
    {
        var body = JsonSerializer.Serialize(
            AccountOrderPayload.FromFields(new Dictionary<string, object?> { ["limitPrice"] = 0.1, ["orderQty"] = 0.1f }.ToList()), RestOptions());
        Assert.Contains("\"limitPrice\":0.1", body);
        Assert.Contains("\"orderQty\":0.1", body);
        Assert.DoesNotContain("0.1000000000000000055511", body);
    }

    [Fact]
    public void OrderBodyRejectsNonFiniteFloats()
    {
        foreach (var text in Vectors.GetProperty("serialize_float_reject").EnumerateArray().Select(e => e.GetString()!))
        {
            var d = text == "NaN" ? double.NaN : text == "Infinity" ? double.PositiveInfinity : double.NegativeInfinity;
            Assert.Throws<ArgumentException>(() => AccountOrderPayload.FromFields(new Dictionary<string, object?> { ["limitPrice"] = d }.ToList()));
            Assert.Throws<ArgumentException>(() => AccountOrderPayload.FromFields(new Dictionary<string, object?> { ["limitPrice"] = (float)d }.ToList()));
        }
    }
}
