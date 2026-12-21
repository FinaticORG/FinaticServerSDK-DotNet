using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Finatic.Server.Tests;

public class WebhookTests
{
    private static JsonElement Root()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "webhook-signature-fixtures.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone();
    }

    private static JsonElement Fixture(JsonElement root, string name) =>
        root.GetProperty("fixtures").EnumerateArray().Single(f => f.GetProperty("name").GetString() == name);

    private static string Sign(string secret, string body) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private static string Reason(Action act) => Assert.Throws<WebhookVerificationException>(act).Reason;

    public static IEnumerable<object[]> CaseNames() =>
        Root().GetProperty("cases").EnumerateArray().Select(c => new object[] { c.GetProperty("name").GetString()! });

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void SharedCases(string name)
    {
        var root = Root();
        var c = root.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        var fx = Fixture(root, c.GetProperty("fixture").GetString()!);
        var headers = fx.GetProperty("headers").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        if (c.TryGetProperty("removeHeaders", out var rm)) foreach (var h in rm.EnumerateArray()) headers.Remove(h.GetString()!);
        if (c.TryGetProperty("setHeaders", out var set)) foreach (var p in set.EnumerateObject()) headers[p.Name] = p.Value.GetString()!;
        var nameCase = c.TryGetProperty("headerNameCase", out var nc) ? nc.GetString() : null;
        var sent = headers.ToDictionary(
            h => nameCase == "lower" ? h.Key.ToLowerInvariant() : nameCase == "upper" ? h.Key.ToUpperInvariant() : h.Key,
            h => h.Value);
        var body = fx.GetProperty("body").GetString()! + (c.TryGetProperty("bodySuffix", out var suf) ? suf.GetString() : "");
        var secrets = c.GetProperty("secrets").EnumerateArray().Select(s => s.GetString()!).ToList();
        var tolerance = (double)c.GetProperty("tolerance").GetInt64();
        var now = DateTimeOffset.FromUnixTimeSeconds(c.GetProperty("now").GetInt64());
        var expect = c.GetProperty("expect").GetString()!;
        if (expect == "ok")
        {
            var ev = FinaticWebhooks.Verify(body, sent, secrets, tolerance, now);
            Assert.False(string.IsNullOrEmpty(ev.EventId));
            Assert.True(ev.IsKnownEventType, ev.EventType);
        }
        else
        {
            Assert.Equal(expect, Reason(() => FinaticWebhooks.Verify(body, sent, secrets, tolerance, now)));
        }
    }

    [Fact]
    public void SingleSecretOverloadsAndV1Helper()
    {
        var root = Root();
        var secret = root.GetProperty("secret").GetString()!;
        var fx = Fixture(root, "position_updated");
        var body = fx.GetProperty("body").GetString()!;
        var headers = fx.GetProperty("headers").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var now = DateTimeOffset.FromUnixTimeSeconds(fx.GetProperty("sentAt").GetInt64());
        var ev = FinaticWebhooks.Verify(body, headers, secret, now: now);
        // byte[] overload with multi-value, lower-cased headers
        var bytes = FinaticWebhooks.Verify(Encoding.UTF8.GetBytes(body),
            headers.Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key.ToLowerInvariant(), new[] { h.Value })), secret, now: now);
        Assert.Equal(ev.EventId, bytes.EventId);
        Assert.True(FinaticWebhooks.VerifySignature(Encoding.UTF8.GetBytes(body), headers["Finatic-Signature"], secret));
        Assert.Equal(300, FinaticWebhooks.DefaultToleranceSeconds);
    }

    [Fact]
    public void UnknownEventTypeAcceptedAndExtraFieldsKept()
    {
        const string secret = "whsec_test";
        var body = """{"companyAccountId":"c","createdAt":"2026-12-12T15:04:05Z","environment":"live","eventId":"evt_1","eventType":"account.future.thing","resource":{"resourceId":"r","resourceType":"x"},"newField":1}""";
        var ev = FinaticWebhooks.Verify(body, new Dictionary<string, string> { ["Finatic-Signature"] = Sign(secret, body) }, secret);
        Assert.False(ev.IsKnownEventType);
        Assert.True(ev.AdditionalProperties.ContainsKey("newField"));
    }

    [Theory]
    [InlineData("not json", "invalid_payload")]
    [InlineData("[1,2]", "invalid_payload")]
    [InlineData("""{"createdAt":"2026-12-12T15:04:05Z","eventId":"e"}""", "invalid_payload")]
    public void InvalidPayload(string body, string want)
    {
        const string secret = "whsec_test";
        Assert.Equal(want, Reason(() => FinaticWebhooks.Verify(body, new Dictionary<string, string> { ["Finatic-Signature"] = Sign(secret, body) }, secret)));
    }

    [Fact]
    public void EmptySecretThrows() =>
        Assert.Throws<ArgumentException>(() => FinaticWebhooks.Verify("{}", new Dictionary<string, string>(), ""));
}
