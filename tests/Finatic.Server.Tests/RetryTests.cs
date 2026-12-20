using System.Net;
using System.Text;
using Xunit;

namespace Finatic.Server.Tests;

public class RetryTests
{
    private sealed class Sequence : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _responses;
        public List<(HttpRequestMessage Req, string? Body)> Calls { get; } = new();
        public Sequence(params Func<HttpResponseMessage>[] responses) => _responses = new(responses);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request, request.Content == null ? null : await request.Content.ReadAsStringAsync(ct)));
            Assert.Equal(SdkInfo.HeaderValue, FakeHttp.Header(request, SdkInfo.HeaderName));
            return _responses.Count > 0 ? _responses.Dequeue()() : new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static Func<HttpResponseMessage> Status(int code, string? retryAfter = null) => () =>
    {
        var r = new HttpResponseMessage((HttpStatusCode)code);
        if (retryAfter != null) r.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return r;
    };

    private static (HttpClient Client, Sequence Inner, List<TimeSpan> Slept) Make(int maxRetries, params Func<HttpResponseMessage>[] responses)
    {
        var inner = new Sequence(responses);
        var slept = new List<TimeSpan>();
        var handler = new FinaticRetryHandler(maxRetries)
        {
            InnerHandler = inner,
            Delay = (d, _) => { slept.Add(d); return Task.CompletedTask; },
            Random = () => 0.5,
        };
        return (new HttpClient(handler), inner, slept);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task RetriesGetOnRetryableStatuses(int status)
    {
        var (client, inner, slept) = Make(3, Status(status), Status(status));
        var resp = await client.GetAsync("http://x/a");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(3, inner.Calls.Count);
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500) }, slept);
    }

    [Fact]
    public async Task DoesNotRetryOtherStatuses()
    {
        var (client, inner, _) = Make(3, Status(500));
        Assert.Equal(HttpStatusCode.InternalServerError, (await client.GetAsync("http://x/a")).StatusCode);
        Assert.Single(inner.Calls);
    }

    [Fact]
    public async Task WritesRetriedOnlyWithIdempotencyKey()
    {
        var (c1, i1, _) = Make(3, Status(503));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c1.PostAsync("http://x/a", new StringContent("{\"a\":1}"))).StatusCode);
        Assert.Single(i1.Calls);

        var (c2, i2, _) = Make(3, Status(503));
        var req = new HttpRequestMessage(HttpMethod.Post, "http://x/a") { Content = new StringContent("{\"a\":1}", Encoding.UTF8, "application/json") };
        req.Headers.Add("Idempotency-Key", "k1");
        Assert.Equal(HttpStatusCode.OK, (await c2.SendAsync(req)).StatusCode);
        Assert.Equal(2, i2.Calls.Count);
        Assert.Equal("{\"a\":1}", i2.Calls[1].Body);

        var (c3, i3, _) = Make(3, Status(503));
        var del = new HttpRequestMessage(HttpMethod.Delete, "http://x/a");
        del.Headers.TryAddWithoutValidation("Idempotency-Key", "  ");
        await c3.SendAsync(del);
        Assert.Single(i3.Calls);
    }

    [Fact]
    public async Task HonorsRetryAfter()
    {
        var (c1, i1, s1) = Make(3, Status(429, "2"));
        await c1.GetAsync("http://x/a");
        Assert.Equal(2, i1.Calls.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), s1[0]);

        var (c2, i2, _) = Make(3, Status(429, "61"));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await c2.GetAsync("http://x/a")).StatusCode);
        Assert.Single(i2.Calls);
    }

    [Fact]
    public void ParseRetryAfterHttpDate()
    {
        var now = new DateTimeOffset(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(5), FinaticRetryHandler.ParseRetryAfter(now.AddSeconds(5).ToString("r"), now));
        Assert.Null(FinaticRetryHandler.ParseRetryAfter("soon", now));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-3")]
    [InlineData("1e30")]
    [InlineData("+5")]
    [InlineData("0x10")]
    [InlineData("1,5")]
    public void ParseRetryAfterRejectsNonDigitValues(string value)
    {
        Assert.Null(FinaticRetryHandler.ParseRetryAfter(value, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void ParseRetryAfterCapsHugeValuesWithoutThrowing()
    {
        Assert.Equal(TimeSpan.FromSeconds(2.5), FinaticRetryHandler.ParseRetryAfter("2.5", DateTimeOffset.UnixEpoch));
        Assert.Equal(TimeSpan.MaxValue, FinaticRetryHandler.ParseRetryAfter(new string('9', 400), DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task HugeRetryAfterIsReturnedNotThrown()
    {
        var (c, inner, _) = Make(3, Status(503, new string('9', 30)));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c.GetAsync("http://x/a")).StatusCode);
        Assert.Single(inner.Calls);
    }

    [Fact]
    public async Task MaxRetriesAndDisable()
    {
        var (c1, i1, _) = Make(3, Status(503), Status(503), Status(503), Status(503), Status(503));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c1.GetAsync("http://x/a")).StatusCode);
        Assert.Equal(4, i1.Calls.Count);
        var (c2, i2, _) = Make(0, Status(503));
        await c2.GetAsync("http://x/a");
        Assert.Single(i2.Calls);
    }

    [Fact]
    public async Task RetriesConnectionErrors()
    {
        var (client, inner, slept) = Make(2, () => throw new HttpRequestException("refused"), () => throw new HttpRequestException("refused"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("http://x/a")).StatusCode);
        Assert.Equal(2, slept.Count);

        var (c2, _, s2) = Make(1, () => throw new HttpRequestException("a"), () => throw new HttpRequestException("b"));
        await Assert.ThrowsAsync<HttpRequestException>(() => c2.GetAsync("http://x/a"));
        Assert.Single(s2);
    }

    [Fact]
    public void BackoffCap() =>
        Assert.True(FinaticRetryHandler.BackoffDelay(10, () => 0.999999) <= FinaticRetryHandler.MaxBackoff);
}
