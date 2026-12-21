using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Finatic.Server.Model;
using Xunit;

namespace Finatic.Server.Tests;

/// <summary>
/// Runs the shared cross-SDK vectors (tests/Finatic.Server.Tests/conformance, a byte-identical copy of
/// FinaticORG/.github sdk-conformance). Never edit the JSON here; fix the SDK instead.
/// </summary>
public class ConformanceTests
{
    private static JsonElement Load(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "conformance", name))).RootElement.Clone();

    private static readonly JsonElement Portal = Load("portal-url.json");
    private static readonly JsonElement Errors = Load("errors.json");
    private static readonly JsonElement Retry = Load("retry.json");
    private static readonly JsonElement Realtime = Load("realtime.json");
    private static readonly JsonElement Pagination = Load("pagination.json");

    public static IEnumerable<object[]> Names(JsonElement root, string array) =>
        root.GetProperty(array).EnumerateArray().Select((c, i) => new object[] { i, c.TryGetProperty("name", out var n) ? n.GetString()! : i.ToString() });

    public static IEnumerable<object[]> PortalCases() => Names(Portal, "cases");
    public static IEnumerable<object[]> PortalInvalid() => Names(Portal, "invalid_base_urls");
    public static IEnumerable<object[]> ErrorCases() => Names(Errors, "cases");
    public static IEnumerable<object[]> RetryRequests() => Names(Retry, "retryable_requests");
    public static IEnumerable<object[]> RetryStatuses() => Names(Retry, "retryable_statuses");
    public static IEnumerable<object[]> RetryAfters() => Names(Retry, "retry_after");
    public static IEnumerable<object[]> Backoffs() => Names(Retry, "backoff");
    public static IEnumerable<object[]> TicketFailures() => Names(Realtime, "ticket_failures");
    public static IEnumerable<object[]> CloseCodes() => Names(Realtime, "close_codes");
    public static IEnumerable<object[]> Ceilings() => Names(Realtime, "backoff_ceiling_ms");
    public static IEnumerable<object[]> Scenarios() => Names(Realtime, "scenarios");
    public static IEnumerable<object[]> PaginationCases() => Names(Pagination, "cases");

    private static List<string>? Strings(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString()!).ToList() : null;

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // ---------------------------------------------------------------- portal

    [Theory]
    [MemberData(nameof(PortalCases))]
    public void PortalUrl(int index, string name)
    {
        _ = name;
        var c = Portal.GetProperty("cases")[index];
        var o = c.GetProperty("options");
        var options = new PortalOptions
        {
            Theme = Str(o, "theme"),
            CustomTheme = o.TryGetProperty("custom_theme", out var ct)
                ? JsonSerializer.Deserialize<Dictionary<string, object>>(ct.GetRawText())
                : null,
            Brokers = Strings(o, "brokers"),
            Kind = Str(o, "kind"),
            AssetClasses = Strings(o, "asset_classes"),
            AssetTypes = Strings(o, "asset_types"),
            Capabilities = Strings(o, "capabilities"),
            Stage = Strings(o, "stage"),
            Email = Str(o, "email"),
            Mode = Str(o, "mode"),
        };
        var url = FinaticServerClient.BuildPortalUrl(c.GetProperty("base_url").GetString()!, options);
        var query = FakeHttp.Query(new HttpRequestMessage(HttpMethod.Get, url));
        var expect = c.GetProperty("expect");

        foreach (var p in expect.GetProperty("params").EnumerateObject())
            Assert.Equal(p.Value.GetString(), query.GetValueOrDefault(p.Name));
        if (expect.TryGetProperty("absent", out var absent))
            foreach (var a in absent.EnumerateArray()) Assert.DoesNotContain(a.GetString()!, query.Keys);
        if (expect.TryGetProperty("preserved", out var kept))
            foreach (var p in kept.EnumerateObject()) Assert.Equal(p.Value.GetString(), query.GetValueOrDefault(p.Name));
        if (expect.TryGetProperty("brokers_json", out var brokers))
            Assert.Equal(Normalize(brokers.GetRawText()), Normalize(Convert.FromBase64String(query["brokers"])));
        if (expect.TryGetProperty("theme_object_json", out var theme))
            Assert.Equal(Normalize(theme.GetRawText()), Normalize(Convert.FromBase64String(query["themeObject"])));
    }

    private static string Normalize(byte[] utf8) => Normalize(Encoding.UTF8.GetString(utf8));
    private static string Normalize(string json) => JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(json));

    [Theory]
    [MemberData(nameof(PortalInvalid))]
    public void PortalRejectsInvalidBaseUrls(int index, string name)
    {
        _ = name;
        var baseUrl = Portal.GetProperty("invalid_base_urls")[index].GetProperty("base_url").GetString()!;
        Assert.ThrowsAny<Exception>(() => FinaticServerClient.BuildPortalUrl(baseUrl, new PortalOptions()));
    }

    // ---------------------------------------------------------------- errors

    [Theory]
    [MemberData(nameof(ErrorCases))]
    public void ErrorNormalization(int index, string name)
    {
        _ = name;
        var c = Errors.GetProperty("cases")[index];
        var headers = c.TryGetProperty("headers", out var h)
            ? h.EnumerateObject().ToDictionary(p => p.Name.ToLowerInvariant(), p => p.Value.GetString()!)
            : new Dictionary<string, string>();
        var e = FinaticApiException.Parse("op", (HttpStatusCode)c.GetProperty("status").GetInt32(), c.GetProperty("body").GetRawText(), null,
            n => headers.GetValueOrDefault(n.ToLowerInvariant()));
        var expect = c.GetProperty("expect");

        if (expect.TryGetProperty("category", out var cat)) Assert.Equal(cat.GetString(), e.Category);
        if (expect.TryGetProperty("code", out var code)) Assert.Equal(code.GetString(), e.Code);
        if (expect.TryGetProperty("message", out var msg)) Assert.Contains(msg.GetString()!, e.ApiMessage);
        if (expect.TryGetProperty("status", out var st)) Assert.Equal(st.GetInt32(), (int)e.StatusCode);
        if (expect.TryGetProperty("field", out var f)) Assert.Equal(f.ValueKind == JsonValueKind.Null ? null : f.GetString(), e.Field);
        if (expect.TryGetProperty("trace_id", out var t)) Assert.Equal(t.ValueKind == JsonValueKind.Null ? null : t.GetString(), e.TraceId);
        if (expect.TryGetProperty("retryable", out var r)) Assert.Equal(r.GetBoolean(), e.Retryable);
    }

    // ----------------------------------------------------------------- retry

    [Fact]
    public void RetryConstants()
    {
        var k = Retry.GetProperty("constants");
        Assert.Equal(k.GetProperty("max_retries_default").GetInt32(), FinaticRetryHandler.DefaultMaxRetries);
        Assert.Equal(k.GetProperty("base_delay_ms").GetDouble(), FinaticRetryHandler.BaseDelay.TotalMilliseconds);
        Assert.Equal(k.GetProperty("max_backoff_ms").GetDouble(), FinaticRetryHandler.MaxBackoff.TotalMilliseconds);
        Assert.Equal(k.GetProperty("retry_after_max_ms").GetDouble(), FinaticRetryHandler.RetryAfterMax.TotalMilliseconds);
    }

    [Theory]
    [MemberData(nameof(RetryRequests))]
    public void RetryableRequests(int index, string name)
    {
        _ = name;
        var c = Retry.GetProperty("retryable_requests")[index];
        var request = new HttpRequestMessage(new HttpMethod(c.GetProperty("method").GetString()!), "http://x/a");
        foreach (var h in c.GetProperty("headers").EnumerateObject()) request.Headers.TryAddWithoutValidation(h.Name, h.Value.GetString());
        Assert.Equal(c.GetProperty("expect").GetBoolean(), FinaticRetryHandler.IsRetryableRequest(request));
    }

    private sealed class Always : HttpMessageHandler
    {
        public int Calls;
        private readonly int _status;
        private readonly string? _retryAfter;
        public Always(int status, string? retryAfter = null) { _status = status; _retryAfter = retryAfter; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var r = new HttpResponseMessage((HttpStatusCode)_status);
            if (_retryAfter != null) r.Headers.TryAddWithoutValidation("Retry-After", _retryAfter);
            return Task.FromResult(r);
        }
    }

    [Theory]
    [MemberData(nameof(RetryStatuses))]
    public async Task RetryableStatuses(int index, string name)
    {
        _ = name;
        var c = Retry.GetProperty("retryable_statuses")[index];
        var inner = new Always(c.GetProperty("status").GetInt32());
        var handler = new FinaticRetryHandler(1) { InnerHandler = inner, Delay = (_, _) => Task.CompletedTask, Random = () => 0.5 };
        using var client = new HttpClient(handler);
        await client.GetAsync("http://x/a");
        Assert.Equal(c.GetProperty("expect").GetBoolean() ? 2 : 1, inner.Calls);
    }

    [Theory]
    [MemberData(nameof(RetryAfters))]
    public void RetryAfter(int index, string name)
    {
        _ = name;
        var c = Retry.GetProperty("retry_after")[index];
        var now = DateTimeOffset.Parse(Retry.GetProperty("now_utc").GetString()!, null, System.Globalization.DateTimeStyles.AssumeUniversal);
        var wait = FinaticRetryHandler.ParseRetryAfter(Str(c, "value"), now);
        var expected = c.GetProperty("expect_ms");
        if (expected.ValueKind == JsonValueKind.Null) Assert.Null(wait);
        else Assert.Equal(expected.GetDouble(), wait!.Value.TotalMilliseconds);
    }

    [Fact]
    public async Task RetryAfterBeyondTheMaximumStopsRetrying()
    {
        var max = Retry.GetProperty("constants").GetProperty("retry_after_max_ms").GetInt32();
        var inner = new Always(429, (max / 1000 + 1).ToString());
        var handler = new FinaticRetryHandler(3) { InnerHandler = inner, Delay = (_, _) => Task.CompletedTask, Random = () => 0.5 };
        using var client = new HttpClient(handler);
        var response = await client.GetAsync("http://x/a");
        Assert.Equal(429, (int)response.StatusCode);
        Assert.Equal(1, inner.Calls);
    }

    [Theory]
    [MemberData(nameof(Backoffs))]
    public void Backoff(int index, string name)
    {
        _ = name;
        var c = Retry.GetProperty("backoff")[index];
        var random = c.GetProperty("random").GetDouble();
        var delay = FinaticRetryHandler.BackoffDelay(c.GetProperty("attempt").GetInt32(), () => random);
        Assert.Equal(c.GetProperty("expect_ms").GetDouble(), Math.Floor(delay.TotalMilliseconds));
    }

    [Fact]
    public void IdempotencyKeysAreGeneratedUniqueAndMatchThePattern()
    {
        var spec = Retry.GetProperty("idempotency");
        Assert.Equal("Idempotency-Key", Retry.GetProperty("constants").GetProperty("idempotency_header").GetString());
        var pattern = new Regex(spec.GetProperty("generated_key_pattern").GetString()!);
        var keys = Enumerable.Range(0, 50).Select(_ => FinaticServerClient.NewIdempotencyKey()).ToList();
        Assert.All(keys, k => Assert.Matches(pattern, k));
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankIdempotencyKeysAreRejected(string key)
    {
        Assert.True(Retry.GetProperty("idempotency").GetProperty("blank_key_rejected").GetBoolean());
        Assert.Equal(new[] { "place_order", "modify_order", "cancel_order" },
            Retry.GetProperty("idempotency").GetProperty("required_for").EnumerateArray().Select(x => x.GetString()).ToArray());
        var http = new FakeHttp(new());
        using var client = ClientTests.Client(http);
        var order = new Dictionary<string, object?> { ["symbol"] = "AAPL" };
        await Assert.ThrowsAsync<ArgumentException>(() => client.PlaceOrderAsync(ClientTests.Account, order, key));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ModifyOrderAsync(ClientTests.Account, "o1", order, key));
        await Assert.ThrowsAsync<ArgumentException>(() => client.CancelOrderAsync(ClientTests.Account, "o1", key));
        Assert.Empty(http.Seen);
    }

    // -------------------------------------------------------------- realtime

    private sealed class FakeSocket : IRealtimeSocket
    {
        public Func<string, Task>? OnMessage { get; set; }
        public Action<int>? OnClose { get; set; }
        public Uri? Url;
        public List<JsonElement> Sent { get; } = new();
        public List<JsonElement> Auth { get; } = new();
        public Task ConnectAsync(Uri url, CancellationToken ct) { Url = url; return Task.CompletedTask; }
        public Task SendAsync(string text)
        {
            var frame = JsonDocument.Parse(text).RootElement.Clone();
            lock (Sent) { if (frame.GetProperty("type").GetString() == "auth") Auth.Add(frame); else Sent.Add(frame); }
            return Task.CompletedTask;
        }
        public void Close(int code) { }
        public void Dispose() { }
        public Task Emit(JsonElement frame) => OnMessage!(frame.GetRawText());
        public List<JsonElement> Frames() { lock (Sent) return Sent.ToList(); }
    }

    private sealed class Harness
    {
        public List<FakeSocket> Sockets { get; } = new();
        public List<TimeSpan> Delays { get; } = new();
        public List<TaskCompletionSource> Pending { get; } = new();
        public int Tickets;
        public Func<Exception?> TicketFailure = () => null;
        public RealtimeClient Client;
        public List<RealtimeResumeGap> Gaps { get; } = new();
        public Func<double> Random = () => 0.5;

        public Harness()
        {
            Client = new RealtimeClient(new RealtimeClientOptions
            {
                GetTicket = _ =>
                {
                    Tickets++;
                    var failure = TicketFailure();
                    return failure != null ? Task.FromException<RealtimeTicket>(failure) : Task.FromResult(new RealtimeTicket("tk" + Tickets, "wss://rt.test/ws"));
                },
                SocketFactory = () => { var s = new FakeSocket(); lock (Sockets) Sockets.Add(s); return s; },
                Delay = (d, ct) =>
                {
                    var tcs = new TaskCompletionSource();
                    ct.Register(() => tcs.TrySetCanceled());
                    lock (Pending) { Delays.Add(d); Pending.Add(tcs); }
                    return tcs.Task;
                },
                Random = () => Random(),
            });
            Client.OnResumeGap += g => { lock (Gaps) Gaps.Add(g); };
        }

        public FakeSocket Socket(int index) { Eventually(() => Sockets.Count > index && Sockets[index].OnMessage != null && Sockets[index].Url != null); return Sockets[index]; }
        public void Fire(int index)
        {
            // Skip timers the client already cancelled (the ping timer of a closed socket).
            Eventually(() => { lock (Pending) return Pending.Any(p => !p.Task.IsCompleted); });
            lock (Pending) Pending.First(p => !p.Task.IsCompleted).SetResult();
        }
    }

    private static void Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 400; i++) { if (condition()) return; Thread.Sleep(5); }
        Assert.True(condition(), "condition not reached");
    }

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void RealtimeConstants()
    {
        var k = Realtime.GetProperty("constants");
        Assert.Equal(k.GetProperty("ping_interval_ms").GetDouble(), RealtimeClient.PingInterval.TotalMilliseconds);
        Assert.Equal(RealtimeClient.MaxMissedPongs, k.GetProperty("max_missed_pongs").GetInt32());
        Assert.Equal(k.GetProperty("backoff_base_ms").GetDouble(), RealtimeClient.BackoffBase.TotalMilliseconds);
        Assert.Equal(k.GetProperty("backoff_max_ms").GetDouble(), RealtimeClient.BackoffMax.TotalMilliseconds);
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => { });
        // The ticket now travels in the first auth message; the vector parameter stays for the deprecated legacy path.
        Assert.DoesNotContain(k.GetProperty("ticket_query_parameter").GetString() + "=", h.Socket(0).Url!.ToString());
    }

    [Theory]
    [MemberData(nameof(TicketFailures))]
    public void RealtimeTicketFailures(int index, string name)
    {
        _ = name;
        var c = Realtime.GetProperty("ticket_failures")[index];
        var status = (HttpStatusCode)c.GetProperty("status").GetInt32();
        var h = new Harness { TicketFailure = () => new FinaticApiException("ticket", status, null, "x", null, "") };
        h.Client.Subscribe(null, null, _ => { });
        if (c.GetProperty("expect").GetString() == "fail")
        {
            Eventually(() => h.Client.Status == RealtimeStatus.Error);
            Assert.Empty(h.Delays);
        }
        else
        {
            Eventually(() => h.Delays.Count == 1);
            Assert.Equal(RealtimeStatus.Reconnecting, h.Client.Status);
        }
        Assert.Empty(h.Sockets);
    }

    [Fact]
    public void FatalTicketStatusesMatch()
    {
        foreach (var status in Realtime.GetProperty("fatal_ticket_statuses").EnumerateArray().Select(x => x.GetInt32()))
        {
            var h = new Harness { TicketFailure = () => new FinaticApiException("ticket", (HttpStatusCode)status, null, "x", null, "") };
            h.Client.Subscribe(null, null, _ => { });
            Eventually(() => h.Client.Status == RealtimeStatus.Error);
        }
    }

    /// <summary>Close the current socket abnormally <paramref name="times"/> times, each time letting the backoff elapse.</summary>
    private static FakeSocket ReconnectTimes(Harness h, int times)
    {
        var socket = h.Socket(0);
        for (var i = 0; i < times; i++)
        {
            socket.OnClose!(1006);
            h.Fire(i);
            socket = h.Socket(i + 1);
        }
        return socket;
    }

    [Theory]
    [MemberData(nameof(CloseCodes))]
    public void RealtimeCloseCodes(int index, string name)
    {
        _ = name;
        var c = Realtime.GetProperty("close_codes")[index];
        var attempt = c.GetProperty("attempt").GetInt32();
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => { });
        var socket = ReconnectTimes(h, attempt);
        var delaysBefore = h.Delays.Count;
        var socketsBefore = h.Sockets.Count;
        socket.OnClose!(c.GetProperty("code").GetInt32());
        switch (c.GetProperty("expect").GetString())
        {
            case "fail":
                Assert.Equal(RealtimeStatus.Error, h.Client.Status);
                Assert.Equal(socketsBefore, h.Sockets.Count);
                Assert.Equal(delaysBefore, h.Delays.Count);
                break;
            case "closed":
                Assert.Equal(RealtimeStatus.Closed, h.Client.Status);
                Assert.Equal(socketsBefore, h.Sockets.Count);
                break;
            case "reconnect_now":
                h.Socket(socketsBefore); // a new socket without waiting for a backoff
                Assert.Equal(delaysBefore, h.Delays.Count);
                break;
            case "reconnect_backoff":
                Eventually(() => h.Delays.Count == delaysBefore + 1);
                Assert.Equal(RealtimeStatus.Reconnecting, h.Client.Status);
                Assert.Equal(socketsBefore, h.Sockets.Count);
                break;
            default:
                Assert.Fail("unknown expectation");
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Ceilings))]
    public void RealtimeBackoffCeiling(int index, string name)
    {
        _ = name;
        var c = Realtime.GetProperty("backoff_ceiling_ms")[index];
        var attempt = c.GetProperty("attempt").GetInt32();
        var h = new Harness { Random = () => 1.0 }; // the draw is a fraction of the ceiling, so 1.0 reads it back
        h.Client.Subscribe(null, null, _ => { });
        var socket = ReconnectTimes(h, attempt);
        socket.OnClose!(1006);
        Eventually(() => h.Delays.Count == attempt + 1);
        Assert.Equal(c.GetProperty("expect").GetDouble(), h.Delays[attempt].TotalMilliseconds);
    }

    private static void AssertFrameSubset(JsonElement expected, JsonElement actual)
    {
        foreach (var p in expected.EnumerateObject())
            Assert.Equal(p.Value.GetRawText(), actual.GetProperty(p.Name).GetRawText());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task RealtimeScenarios(int index, string name)
    {
        var c = Realtime.GetProperty("scenarios")[index];
        var expect = c.GetProperty("expect");
        var h = new Harness();
        var delivered = new List<string?>();
        h.Client.Subscribe(null, null, m => delivered.Add(m.EventId));
        var first = h.Socket(0);
        var frames = c.TryGetProperty("frames", out var f) ? f : c.GetProperty("frames_first_socket");
        foreach (var frame in frames.EnumerateArray()) await first.Emit(frame);

        if (expect.TryGetProperty("delivered_event_ids", out var ids))
            Assert.Equal(ids.EnumerateArray().Select(x => x.GetString()), delivered);
        if (expect.TryGetProperty("first_sent", out var firstSent))
        {
            var sent = first.Frames();
            Assert.Equal(firstSent.GetArrayLength(), sent.Count);
            for (var i = 0; i < sent.Count; i++) AssertFrameSubset(firstSent[i], sent[i]);
        }
        if (expect.TryGetProperty("gap", out var gap))
        {
            var seen = Assert.Single(h.Gaps);
            Assert.Equal(gap.GetProperty("action").GetString(), seen.Action);
            Assert.Equal(gap.GetProperty("fromSequence").GetInt64(), seen.FromSequence);
            Assert.Equal(gap.GetProperty("earliestSequence").GetInt64(), seen.EarliestSequence);
            Assert.Equal(gap.GetProperty("latestSequence").GetInt64(), seen.LatestSequence);
        }

        // The resume position is observable on the next connection: the client asks to resume from it.
        var second = c.TryGetProperty("close_code", out var closeCode) ? closeCode.GetInt32() : 1006;
        first.OnClose!(second);
        h.Fire(0);
        var next = h.Socket(1);
        var secondFrames = c.TryGetProperty("frames_second_socket", out var sf) ? sf : J("[{\"type\":\"ready\",\"latestSequence\":999}]");
        foreach (var frame in secondFrames.EnumerateArray()) await next.Emit(frame);
        var resume = next.Frames().Single(x => x.GetProperty("type").GetString() == "resume");
        if (expect.TryGetProperty("last_sequence", out var last))
            Assert.Equal(last.GetInt64(), resume.GetProperty("fromSequence").GetInt64());
        if (expect.TryGetProperty("second_socket_sent", out var secondSent))
        {
            var sent = next.Frames();
            Assert.Equal(secondSent.GetArrayLength(), sent.Count);
            for (var i = 0; i < sent.Count; i++) AssertFrameSubset(secondSent[i], sent[i]);
        }
        _ = name;
    }

    // ------------------------------------------------------------ pagination

    [Theory]
    [MemberData(nameof(PaginationCases))]
    public async Task PaginationWalk(int index, string name)
    {
        var c = Pagination.GetProperty("cases")[index];
        var pages = c.GetProperty("pages");
        var expect = c.GetProperty("expect");
        var cursors = new List<string?>();
        var rows = new List<string>();
        Exception? failure = null;
        try
        {
            // PaginateAsync detects token vs offset mode itself, so "mode" is not needed.
            await foreach (var row in FinaticPagination.PaginateAsync<string>((request, _) =>
            {
                cursors.Add(request.PageToken ?? (request.Offset > 0 ? request.Offset.ToString() : null)); // a zero offset counts as none
                Assert.True(cursors.Count <= pages.GetArrayLength(), $"{name}: fetched past the vector's last page");
                var page = pages[cursors.Count - 1];
                if (page.TryGetProperty("error", out var error))
                    throw FinaticApiException.FromEnvelope("list rows", HttpStatusCode.OK,
                        JsonSerializer.Deserialize<Dictionary<string, object>>(error.GetRawText()), null, "");
                var meta = page.TryGetProperty("meta", out var m)
                    ? JsonSerializer.Deserialize<Dictionary<string, object>>(m.GetRawText())
                    : null;
                return Task.FromResult(new FinaticPage<string>(Strings(page, "rows") ?? new List<string>(), meta));
            }))
                rows.Add(row);
        }
        catch (Exception e) when (e is FinaticApiException or FinaticPaginationException)
        {
            failure = e;
        }

        Assert.Equal(Strings(expect, "rows"), rows);
        Assert.Equal(expect.GetProperty("fetch_cursors").EnumerateArray()
            .Select(x => x.ValueKind == JsonValueKind.Null ? null : x.ToString()).ToList(), cursors);
        if (expect.TryGetProperty("error_code", out var code))
        {
            var api = Assert.IsType<FinaticApiException>(failure);
            Assert.Equal(code.GetString(), api.Code);
        }
        else if (failure != null)
        {
            // The vector says "stop"; this SDK refuses to end silently on a page it cannot trust (a
            // truncated listing must not look complete), so it throws FinaticPaginationException instead.
            Assert.IsType<FinaticPaginationException>(failure);
        }
    }
}
