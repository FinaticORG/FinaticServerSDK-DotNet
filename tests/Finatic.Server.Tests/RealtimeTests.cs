using System.Text.Json;
using Xunit;

namespace Finatic.Server.Tests;

public class RealtimeTests
{
    private sealed class FakeSocket : IRealtimeSocket
    {
        public Func<string, Task>? OnMessage { get; set; }
        public Action<int>? OnClose { get; set; }
        public Uri? Url;
        public List<JsonElement> Sent { get; } = new();
        public List<JsonElement> Auth { get; } = new();
        public int? ClosedWith;
        public bool FailConnect;
        public Task ConnectAsync(Uri url, CancellationToken ct) { Url = url; return FailConnect ? Task.FromException(new IOException("down")) : Task.CompletedTask; }
        public Task SendAsync(string text)
        {
            var frame = JsonDocument.Parse(text).RootElement.Clone();
            lock (Sent) { if (frame.GetProperty("type").GetString() == "auth") Auth.Add(frame); else Sent.Add(frame); }
            return Task.CompletedTask;
        }
        public void Close(int code) => ClosedWith = code;
        public void Dispose() { }
        public Task Emit(object frame) => OnMessage!(JsonSerializer.Serialize(frame));
        public IEnumerable<string> Types() { lock (Sent) return Sent.Select(s => s.GetProperty("type").GetString()!).ToList(); }
    }

    private sealed class Harness
    {
        public List<FakeSocket> Sockets { get; } = new();
        public List<TimeSpan> Delays { get; } = new();
        public List<TaskCompletionSource> Pending { get; } = new();
        public int Tickets;
        public bool FailNextConnect;
        public Func<Exception?> TicketFailure = () => null;
        public RealtimeClient Client;
        public List<(RealtimeStatus, RealtimeError?)> Statuses { get; } = new();
        public List<RealtimeError> Errors { get; } = new();
        public List<RealtimeResumeGap> Gaps { get; } = new();

        public Harness(TimeSpan? readyTimeout = null)
        {
            Client = new RealtimeClient(new RealtimeClientOptions
            {
                ReadyTimeout = readyTimeout,
                GetTicket = _ =>
                {
                    Tickets++;
                    var failure = TicketFailure();
                    if (failure != null) return Task.FromException<RealtimeTicket>(failure);
                    return Task.FromResult(new RealtimeTicket("tk" + Tickets, "wss://rt.test/ws"));
                },
                SocketFactory = () => { var s = new FakeSocket { FailConnect = FailNextConnect }; FailNextConnect = false; lock (Sockets) Sockets.Add(s); return s; },
                Delay = (d, ct) =>
                {
                    var tcs = new TaskCompletionSource();
                    ct.Register(() => tcs.TrySetCanceled());
                    lock (Pending) { Delays.Add(d); Pending.Add(tcs); }
                    return tcs.Task;
                },
                Random = () => 0.5,
            });
            Client.OnStatusChange += (s, e) => { lock (Statuses) Statuses.Add((s, e)); };
            Client.OnError += e => { lock (Errors) Errors.Add(e); };
            Client.OnResumeGap += g => { lock (Gaps) Gaps.Add(g); };
        }

        public FakeSocket Socket(int index = 0) { Eventually(() => Sockets.Count > index && Sockets[index].OnMessage != null && Sockets[index].Url != null); return Sockets[index]; }
        public void Fire() { TaskCompletionSource t; lock (Pending) { t = Pending.First(p => !p.Task.IsCompleted); } t.SetResult(); }
    }

    private static void Eventually(Func<bool> condition, Func<string>? what = null)
    {
        for (var i = 0; i < 400; i++) { if (condition()) return; Thread.Sleep(5); }
        Assert.True(condition(), "condition not reached " + what?.Invoke());
    }

    private static object Ready(long latest = 5, int heartbeat = 30) => new { type = "ready", latestSequence = latest, heartbeatSeconds = heartbeat };
    private static object Event(string sub, string id, long seq) => new { type = "event", sequence = seq, subscriptionId = sub, @event = new { eventId = id, eventType = "order.created" } };

    [Fact]
    public async Task ReadySubscribesDeliversAndDedupes()
    {
        var h = new Harness();
        var got = new List<RealtimeMessage>();
        h.Client.Subscribe(new[] { "order.created" }, new[] { "acc1" }, m => got.Add(m));
        var socket = h.Socket();
        Assert.Equal("wss://rt.test/ws", socket.Url!.ToString());
        Eventually(() => socket.Auth.Count == 1);
        Assert.Equal("tk1", socket.Auth[0].GetProperty("ticket").GetString());
        await socket.Emit(Ready());
        Assert.Equal(new[] { "subscribe" }, socket.Types());
        var sub = socket.Sent[0];
        Assert.Equal("s1", sub.GetProperty("subscriptionId").GetString());
        Assert.Equal("order.created", sub.GetProperty("eventTypes")[0].GetString());
        Assert.Equal("acc1", sub.GetProperty("accountIds")[0].GetString());
        Assert.Equal(RealtimeStatus.Open, h.Client.Status);

        await socket.Emit(Event("s1", "e1", 6));
        await socket.Emit(Event("s1", "e1", 7)); // duplicate
        await socket.Emit(Event("s1", "e2", 8));
        await socket.Emit(Event("nope", "e3", 9)); // unknown subscription
        Assert.Equal(new[] { "e1", "e2" }, got.Select(m => m.EventId));
        Assert.Equal("order.created", got[0].EventType);
    }

    [Fact]
    public async Task EventsWithoutEventIdAreNotDeduped()
    {
        var h = new Harness();
        var got = new List<long>();
        h.Client.Subscribe(null, null, m => got.Add(m.Sequence));
        var socket = h.Socket();
        await socket.Emit(Ready());
        await socket.Emit(new { type = "event", sequence = 6, subscriptionId = "s1", @event = new { eventType = "order.created" } });
        await socket.Emit(new { type = "event", sequence = 7, subscriptionId = "s1", @event = new { eventType = "order.created" } });
        await socket.Emit(new { type = "event", sequence = 8, subscriptionId = "s1", @event = new { eventId = "", eventType = "order.created" } });
        await socket.Emit(new { type = "event", sequence = 9, subscriptionId = "s1", @event = new { eventId = "", eventType = "order.created" } });
        Assert.Equal(new long[] { 6, 7, 8, 9 }, got);
    }

    [Fact]
    public async Task HandlerFailureIsReplayedOnResume()
    {
        var h = new Harness();
        var fail = true;
        var got = new List<string?>();
        h.Client.Subscribe(null, null, m =>
        {
            if (m.EventId == "boom" && fail) { fail = false; throw new InvalidOperationException("handler failed"); }
            got.Add(m.EventId);
        });
        var first = h.Socket();
        await first.Emit(Ready(5));
        await first.Emit(Event("s1", "e1", 6));
        await first.Emit(Event("s1", "boom", 7));
        Assert.Equal("handler_error", Assert.Single(h.Errors).Code);
        first.OnClose!(1006);
        Eventually(() => { lock (h.Pending) return h.Pending.Any(p => !p.Task.IsCompleted); });
        h.Fire();
        var second = h.Socket(1);
        await second.Emit(Ready(20));
        Assert.Equal(6, second.Sent[1].GetProperty("fromSequence").GetInt64()); // not 7: the failed event is not the resume position
        await second.Emit(Event("s1", "boom", 7));
        Assert.Equal(new[] { "e1", "boom" }, got); // and it is not marked as seen
    }

    [Fact]
    public void NoReadyFrameReconnects()
    {
        var h = new Harness(TimeSpan.FromMilliseconds(50));
        h.Client.Subscribe(null, null, _ => { });
        var first = h.Socket();
        Eventually(() => first.ClosedWith == 1000, () => "first socket not closed");
        Assert.Equal(RealtimeStatus.Reconnecting, h.Client.Status);
        Eventually(() => { lock (h.Pending) return h.Pending.Any(p => !p.Task.IsCompleted); });
        h.Fire();
        var second = h.Socket(1);
        Assert.Equal(2, h.Tickets);
        Assert.NotSame(first, second);
    }

    [Fact]
    public async Task StatusListenerRunsOutsideTheLock()
    {
        var h = new Harness();
        Exception? fromOtherThread = null;
        var reentered = false;
        h.Client.OnStatusChange += (status, _) =>
        {
            if (status != RealtimeStatus.Open || reentered) return;
            reentered = true;
            // A listener that waits on another thread using the client used to deadlock (the lock was held).
            var other = Task.Run(() => h.Client.Subscribe(null, null, _ => { }));
            if (!other.Wait(TimeSpan.FromSeconds(5))) fromOtherThread = new TimeoutException("deadlock");
            else if (other.Exception != null) fromOtherThread = other.Exception;
        };
        h.Client.Subscribe(null, null, _ => { });
        var socket = h.Socket();
        await socket.Emit(Ready());
        Eventually(() => reentered);
        Assert.Null(fromOtherThread);
    }

    [Fact]
    public async Task ReconnectResumesFromLastSequenceWithNewTicket()
    {
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => { });
        var first = h.Socket();
        await first.Emit(Ready(5));
        await first.Emit(Event("s1", "e1", 9));
        first.OnClose!(1006);
        Assert.Equal(RealtimeStatus.Reconnecting, h.Client.Status);
        Eventually(() => h.Delays.Any(d => d != TimeSpan.FromSeconds(30)));
        Assert.Equal(TimeSpan.FromMilliseconds(250), h.Delays.Single(d => d != TimeSpan.FromSeconds(30))); // full jitter: 0.5 * 500ms
        h.Fire();
        var second = h.Socket(1);
        Assert.Equal("wss://rt.test/ws", second.Url!.ToString());
        Eventually(() => second.Auth.Count == 1);
        Assert.Equal("tk2", second.Auth[0].GetProperty("ticket").GetString());
        await second.Emit(Ready(20));
        Assert.Equal(new[] { "subscribe", "resume" }, second.Types());
        Assert.Equal(9, second.Sent[1].GetProperty("fromSequence").GetInt64());
        Assert.Equal(RealtimeStatus.Open, h.Client.Status);
    }

    [Fact]
    public async Task ResumeGapIsEmitted()
    {
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => { });
        var s = h.Socket();
        await s.Emit(Ready());
        await s.Emit(new { type = "resume_gap", fromSequence = 5, earliestSequence = 50, latestSequence = 80 });
        var gap = Assert.Single(h.Gaps);
        Assert.Equal("refresh_via_rest", gap.Action);
        Assert.Equal(80, gap.LatestSequence);
    }

    [Theory]
    [InlineData(4400)]
    [InlineData(4403)]
    public async Task FatalCloseCodesStopWithError(int code)
    {
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => { });
        var s = h.Socket();
        await s.Emit(Ready());
        s.OnClose!(code);
        Assert.Equal(RealtimeStatus.Error, h.Client.Status);
        Assert.Equal(code.ToString(), h.Client.Error!.Code);
        Assert.Single(h.Sockets); // no reconnect
    }

    [Fact]
    public async Task NormalCloseIsClosedAndAuthCloseGetsOneImmediateTicket()
    {
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => { });
        var s = h.Socket();
        await s.Emit(Ready());
        s.OnClose!(4401);
        var second = h.Socket(1); // immediate: no backoff delay was scheduled
        Assert.DoesNotContain(h.Delays, d => d != TimeSpan.FromSeconds(30));
        await second.Emit(Ready());
        second.OnClose!(1000);
        Assert.Equal(RealtimeStatus.Closed, h.Client.Status);
    }

    [Fact]
    public void TicketFailuresFatalOrBackoff()
    {
        var fatal = new Harness { TicketFailure = () => new FinaticApiException("ticket", System.Net.HttpStatusCode.Forbidden, "forbidden", "no", null, "") };
        fatal.Client.Subscribe(null, null, _ => { });
        Eventually(() => fatal.Client.Status == RealtimeStatus.Error);
        Assert.Equal("403", fatal.Client.Error!.Code);

        var transient = new Harness { TicketFailure = () => new FinaticApiException("ticket", System.Net.HttpStatusCode.BadGateway, null, "down", null, "") };
        transient.Client.Subscribe(null, null, _ => { });
        Eventually(() => transient.Delays.Count == 1);
        Assert.Equal(RealtimeStatus.Reconnecting, transient.Client.Status);
    }

    [Fact]
    public void SocketConnectFailureBacksOff()
    {
        var h = new Harness();
        h.FailNextConnect = true;
        h.Client.Subscribe(null, null, _ => { });
        Eventually(() => h.Delays.Count == 1);
        Assert.Equal(RealtimeStatus.Reconnecting, h.Client.Status);
    }

    [Fact]
    public async Task PingTimeoutReconnectsAfterTwoMissedPongs()
    {
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => { });
        var s = h.Socket();
        await s.Emit(Ready(1, 10));
        Eventually(() => h.Pending.Count >= 1);
        Assert.Equal(TimeSpan.FromSeconds(10), h.Delays[0]);
        h.Fire();
        Eventually(() => s.Types().Count(t => t == "ping") == 1);
        await s.Emit(new { type = "pong" });
        Eventually(() => h.Pending.Count >= 2);
        h.Fire(); // ping 1 again (pong reset the counter)
        Eventually(() => s.Types().Count(t => t == "ping") == 2);
        Eventually(() => h.Pending.Count >= 3);
        h.Fire(); // ping 2, still no pong
        Eventually(() => s.Types().Count(t => t == "ping") == 3);
        Eventually(() => h.Pending.Count >= 4);
        h.Fire(); // two missed pongs: reconnect
        Eventually(() => h.Client.Status == RealtimeStatus.Reconnecting);
        Assert.Equal(1000, s.ClosedWith);
    }

    [Fact]
    public async Task HandlerExceptionsGoToOnErrorAndServerErrorsAreEmitted()
    {
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => throw new InvalidOperationException("boom"));
        var s = h.Socket();
        await s.Emit(Ready());
        await s.Emit(Event("s1", "e1", 6));
        Assert.Equal("handler_error", Assert.Single(h.Errors).Code);
        await s.Emit(new { type = "error", code = "invalid_subscription", message = "bad", requestId = "s1" });
        Assert.Equal("invalid_subscription", h.Errors[1].Code);
        Eventually(() => s.ClosedWith == 1000); // the rejected subscription was the last one
    }

    [Fact]
    public async Task UnsubscribeLastClosesSocket()
    {
        var h = new Harness();
        var a = h.Client.Subscribe(null, null, _ => { });
        var s = h.Socket();
        await s.Emit(Ready());
        var b = h.Client.Subscribe(null, null, _ => { });
        Eventually(() => s.Types().Count(t => t == "subscribe") == 2);
        a.Unsubscribe();
        Eventually(() => s.Types().Contains("unsubscribe"));
        b.Unsubscribe();
        Assert.Equal(RealtimeStatus.Closed, h.Client.Status);
        Assert.Equal(1000, s.ClosedWith);
    }

    [Fact]
    public void RealtimeRequiresAStartedSession()
    {
        using var client = ClientTests.Client(new FakeHttp(new()));
        Assert.Throws<InvalidOperationException>(() => client.Realtime());
    }

    [Fact]
    public async Task ResumeGapWithNothingBufferedHasNullEarliestAndMalformedFramesAreIgnored()
    {
        var h = new Harness();
        h.Client.Subscribe(null, null, _ => { });
        var socket = h.Socket();
        await socket.Emit(Ready(5));
        await socket.Emit(new { type = "resume_gap", fromSequence = 1, earliestSequence = (long?)null, latestSequence = 9 });
        await socket.Emit(new { type = "resume_gap", fromSequence = "a", earliestSequence = 1, latestSequence = 50 });
        await socket.Emit(new { type = "resume_gap", fromSequence = 1 });
        await socket.Emit(new { type = "event", sequence = 99, subscriptionId = "s1" }); // no event object: ignored whole
        var gap = Assert.Single(h.Gaps);
        Assert.Null(gap.EarliestSequence);
        Assert.Equal(9, gap.LatestSequence);
        socket.OnClose!(1006);
        Eventually(() => { lock (h.Pending) return h.Pending.Any(p => !p.Task.IsCompleted); });
        h.Fire();
        var next = h.Socket(1);
        await next.Emit(Ready(20));
        Assert.Equal(9, next.Sent.Last().GetProperty("fromSequence").GetInt64());
    }

    [Fact]
    public async Task FractionalHeartbeatAndSendPacing()
    {
        var h = new Harness();
        for (var i = 0; i < 12; i++) h.Client.Subscribe(null, null, _ => { });
        var socket = h.Socket();
        await socket.Emit(new { type = "ready", latestSequence = 5, heartbeatSeconds = 0.25, limits = new { maxMessagesPerSecond = 10 } });
        Eventually(() => { lock (h.Pending) return h.Delays.Count > 0; });
        Assert.Contains(TimeSpan.FromSeconds(0.25), h.Delays);
        Assert.Equal(10, socket.Types().Count()); // the window is full: two subscribes wait
        for (var i = 0; i < 300 && socket.Types().Count() < 12; i++) await Task.Delay(10);
        Assert.Equal(12, socket.Types().Count());
        Assert.All(socket.Types(), t => Assert.Equal("subscribe", t));
    }
}
