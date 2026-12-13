using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Finatic.Server.Tests;

public class WebhookTests
{
    private sealed record Fixture(string Name, string Body, Dictionary<string, string> Headers, string CreatedAt);
    private sealed record Fixtures(string Secret, List<Fixture> FixtureList);

    private static Fixtures Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "webhook-signature-fixtures.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var list = doc.RootElement.GetProperty("fixtures").EnumerateArray().Select(f => new Fixture(
            f.GetProperty("name").GetString()!, f.GetProperty("body").GetString()!,
            f.GetProperty("headers").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!),
            f.GetProperty("createdAt").GetString()!)).ToList();
        Assert.NotEmpty(list);
        return new Fixtures(doc.RootElement.GetProperty("secret").GetString()!, list);
    }

    private static DateTimeOffset At(string createdAt, double offsetSeconds = 0) => DateTimeOffset.Parse(createdAt).AddSeconds(offsetSeconds);

    private static string Sign(string secret, string body) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private static string Reason(Action act) => Assert.Throws<WebhookVerificationException>(act).Reason;

    public static IEnumerable<object[]> FixtureNames() => Load().FixtureList.Select(f => new object[] { f.Name });

    [Theory]
    [MemberData(nameof(FixtureNames))]
    public void SenderSignedFixturesVerify(string name)
    {
        var all = Load();
        var f = all.FixtureList.Single(x => x.Name == name);
        var ev = FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret, now: At(f.CreatedAt));
        Assert.False(string.IsNullOrEmpty(ev.EventId));
        Assert.True(ev.IsKnownEventType, ev.EventType);
        if (FinaticWebhooks.GroupedSyncEventResources.ContainsKey(ev.EventType)) Assert.NotNull(ev.SyncSummary);
        Assert.True(FinaticWebhooks.VerifySignature(Encoding.UTF8.GetBytes(f.Body), f.Headers["Finatic-Signature"], all.Secret));
        // byte[] overload with multi-value headers
        var bytes = FinaticWebhooks.Verify(Encoding.UTF8.GetBytes(f.Body),
            f.Headers.Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key.ToLowerInvariant(), new[] { h.Value })), all.Secret, now: At(f.CreatedAt));
        Assert.Equal(ev.EventId, bytes.EventId);
    }

    [Fact]
    public void GroupedSyncSummaryIsDecoded()
    {
        var all = Load();
        var f = all.FixtureList.Single(x => x.Name == "orders_sync_summary");
        var ev = FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret, now: At(f.CreatedAt));
        Assert.Equal("account.orders.updated", ev.EventType);
        Assert.False(string.IsNullOrEmpty(ev.SyncSummary!.Result.ResourceUrl));
    }

    [Fact]
    public void MirroredHeaderAloneVerifies()
    {
        var all = Load();
        var f = all.FixtureList[0];
        var headers = new Dictionary<string, string> { ["x-finatic-signature"] = f.Headers["X-Finatic-Signature"] };
        FinaticWebhooks.Verify(f.Body, headers, all.Secret, now: At(f.CreatedAt));
    }

    [Fact]
    public void Rejections()
    {
        var all = Load();
        var f = all.FixtureList[0];
        var now = At(f.CreatedAt);
        var sig = f.Headers["Finatic-Signature"];
        Assert.Equal("signature_mismatch", Reason(() => FinaticWebhooks.Verify(f.Body + " ", f.Headers, all.Secret, now: now)));
        Assert.Equal("signature_mismatch", Reason(() => FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret + "x", now: now)));
        Assert.Equal("missing_signature", Reason(() => FinaticWebhooks.Verify(f.Body, new Dictionary<string, string>(), all.Secret, now: now)));
        Assert.Equal("invalid_signature_format", Reason(() => FinaticWebhooks.Verify(f.Body, new Dictionary<string, string> { ["Finatic-Signature"] = sig[7..] }, all.Secret, now: now)));
        Assert.Equal("invalid_signature_format", Reason(() => FinaticWebhooks.Verify(f.Body, new Dictionary<string, string> { ["Finatic-Signature"] = "sha256=abcd" }, all.Secret, now: now)));
        Assert.Equal("timestamp_outside_tolerance", Reason(() => FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret, now: At(f.CreatedAt, 301))));
        Assert.Equal("timestamp_outside_tolerance", Reason(() => FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret, now: At(f.CreatedAt, -301))));
    }

    [Fact]
    public void ToleranceWindow()
    {
        var all = Load();
        var f = all.FixtureList[0];
        FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret, now: At(f.CreatedAt, 299));
        FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret, toleranceSeconds: 0);
        FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret, toleranceSeconds: null);
        Assert.Equal(300, FinaticWebhooks.DefaultToleranceSeconds);
        Assert.Equal("timestamp_outside_tolerance",
            Reason(() => FinaticWebhooks.Verify(f.Body, f.Headers, all.Secret, toleranceSeconds: 10, now: At(f.CreatedAt, 11))));
    }

    [Fact]
    public void UnknownEventTypeAcceptedAndExtraFieldsKept()
    {
        const string secret = "whsec_test";
        var body = """{"companyAccountId":"c","createdAt":"2026-12-12T15:04:05Z","environment":"live","eventId":"evt_1","eventType":"account.future.thing","resource":{"resourceId":"r","resourceType":"x"},"newField":1}""";
        var ev = FinaticWebhooks.Verify(body, new Dictionary<string, string> { ["Finatic-Signature"] = Sign(secret, body) }, secret, toleranceSeconds: 0);
        Assert.False(ev.IsKnownEventType);
        Assert.True(ev.AdditionalProperties.ContainsKey("newField"));
    }

    [Theory]
    [InlineData("not json", "invalid_payload")]
    [InlineData("[1,2]", "invalid_payload")]
    [InlineData("""{"eventId":"e"}""", "missing_timestamp")]
    [InlineData("""{"createdAt":"2026-12-12T15:04:05Z","eventId":"e"}""", "invalid_payload")]
    public void InvalidPayloadAndTimestamp(string body, string want)
    {
        const string secret = "whsec_test";
        Assert.Equal(want, Reason(() => FinaticWebhooks.Verify(body, new Dictionary<string, string> { ["Finatic-Signature"] = Sign(secret, body) }, secret,
            now: new DateTimeOffset(2026, 12, 12, 15, 4, 5, TimeSpan.Zero))));
    }

    [Fact]
    public void EmptySecretThrows() =>
        Assert.Throws<ArgumentException>(() => FinaticWebhooks.Verify("{}", new Dictionary<string, string>(), ""));

    [Fact]
    public void OrdersSummaryWithoutFillsCreatedRejected()
    {
        const string secret = "whsec_test";
        var body = """{"companyAccountId":"c","createdAt":"2026-12-12T15:04:05Z","environment":"live","eventId":"evt_1","eventType":"account.orders.updated","resource":{"accountId":"a","grantId":"g","resourceId":"r","resourceType":"orders"},"data":{"batchId":"6f0c5c1e-1111-4a5d-9e7f-1a2b3c4d5e6f","origin":"poll","completedAt":"2026-12-12T15:04:05Z","changeCounts":{"created":1,"updated":0,"deleted":0,"unchanged":0},"result":{"resourceUrl":"/api/v1/accounts/a/orders","cursor":"c"}}}""";
        Assert.Equal("invalid_payload", Reason(() =>
            FinaticWebhooks.Verify(body, new Dictionary<string, string> { ["Finatic-Signature"] = Sign(secret, body) }, secret, toleranceSeconds: 0)));
    }
}
