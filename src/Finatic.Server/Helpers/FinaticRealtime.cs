// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Finatic.Server.Api;
using Finatic.Server.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Finatic.Server
{
    /// <summary>Connection state: <c>Idle</c> until the first subscription, <c>Error</c> after a close that is not retried.</summary>
    public enum RealtimeStatus { Idle, Connecting, Open, Reconnecting, Closed, Error }

    /// <summary>A one-time WebSocket ticket. Valid for about 30 seconds.</summary>
    public sealed record RealtimeTicket(string Ticket, string Url, DateTimeOffset? ExpiresAt = null);

    /// <summary>One delivered frame: the webhook-shaped event plus its place in the stream.</summary>
    public sealed record RealtimeMessage(long Sequence, string SubscriptionId, JsonElement Event)
    {
        /// <summary><c>event.eventId</c>.</summary>
        public string? EventId => Event.ValueKind == JsonValueKind.Object && Event.TryGetProperty("eventId", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        /// <summary><c>event.eventType</c>.</summary>
        public string? EventType => Event.ValueKind == JsonValueKind.Object && Event.TryGetProperty("eventType", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// <summary>The server could not replay everything since the last processed sequence: reload state through REST.</summary>
    /// <remarks><c>EarliestSequence</c> is null when the server has nothing buffered.</remarks>
    public sealed record RealtimeResumeGap(string Action, long FromSequence, long? EarliestSequence, long LatestSequence);

    /// <summary>Failure reported by the realtime client (fatal close, server error frame, handler exception).</summary>
    public sealed class RealtimeError : Exception
    {
        /// <summary>Server error code, close code, HTTP status or <c>handler_error</c>.</summary>
        public string? Code { get; }
        /// <summary>The subscription the error belongs to, when known.</summary>
        public string? SubscriptionId { get; }

        /// <summary>Create the error.</summary>
        public RealtimeError(string message, string? code = null, string? subscriptionId = null, Exception? inner = null) : base(message, inner)
        {
            Code = code;
            SubscriptionId = subscriptionId;
        }
    }

    /// <summary>Returned by <see cref="RealtimeClient.Subscribe(IEnumerable{string}?, IEnumerable{string}?, Func{RealtimeMessage, Task})"/>.</summary>
    public sealed class RealtimeSubscription
    {
        private readonly Action _unsubscribe;
        internal RealtimeSubscription(string id, Action unsubscribe) { Id = id; _unsubscribe = unsubscribe; }
        /// <summary>Subscription id.</summary>
        public string Id { get; }
        /// <summary>Stop this subscription; the socket closes with the last one.</summary>
        public void Unsubscribe() => _unsubscribe();
    }

    /// <summary>Options for <see cref="RealtimeClient"/>; <see cref="FinaticServerClient.Realtime"/> fills in <see cref="GetTicket"/>.</summary>
    public sealed class RealtimeClientOptions
    {
        /// <summary>Fetches a fresh ticket; called on every connect.</summary>
        public Func<CancellationToken, Task<RealtimeTicket>> GetTicket { get; set; } = null!;
        /// <summary>Creates the socket. Default: <see cref="System.Net.WebSockets.ClientWebSocket"/>.</summary>
        public Func<IRealtimeSocket>? SocketFactory { get; set; }
        /// <summary>Sleep used for backoff and heartbeats. Inject in tests.</summary>
        public Func<TimeSpan, CancellationToken, Task>? Delay { get; set; }
        /// <summary>Random in [0,1) for backoff jitter. Inject in tests.</summary>
        public Func<double>? Random { get; set; }
        /// <summary>
        /// How long to wait for the socket to connect and the server's <c>ready</c> frame before
        /// reconnecting. Default: two heartbeats (60 seconds).
        /// </summary>
        public TimeSpan? ReadyTimeout { get; set; }
    }

    /// <summary>
    /// Realtime WebSocket client: one shared socket per Finatic client, opened on the first
    /// subscription and closed with the last. Beta: realtime is rolling out and may not be enabled
    /// on every environment yet. Use it for live screens; keep webhooks for your backend and REST for
    /// the first load and for recovery after <see cref="OnResumeGap"/>. Listeners and handlers should
    /// return quickly. Status listeners and handlers run outside the client's lock, so they may call
    /// back into the client. An event counts as handled only when its handler completes: if it throws,
    /// the error goes to <see cref="OnError"/> and the event is neither marked as seen nor used as the
    /// resume position, so a resume replays it (unless a later event on the stream is handled first).
    /// </summary>
    public sealed class RealtimeClient : IDisposable
    {
        /// <summary>Default heartbeat interval.</summary>
        public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(30);
        /// <summary>Pings without a pong before the connection is dropped and re-established.</summary>
        public const int MaxMissedPongs = 2;
        /// <summary>Reconnect backoff base.</summary>
        public static readonly TimeSpan BackoffBase = TimeSpan.FromMilliseconds(500);
        /// <summary>Reconnect backoff cap.</summary>
        public static readonly TimeSpan BackoffMax = TimeSpan.FromSeconds(30);
        private const int DedupeCapacity = 1000;
        // The server drops frames past ready.limits.maxMessagesPerSecond (10 when absent): queue sends to stay under it.
        private const int DefaultMessagesPerSecond = 10;
        private static readonly long PacingWindowTicks = (long)((1.0 + 0.05) * System.Diagnostics.Stopwatch.Frequency);
        private static readonly int[] FatalTicketStatuses = { 400, 401, 403, 404, 422 };

        private sealed record Active(string Id, IReadOnlyList<string>? Events, IReadOnlyList<string>? Accounts, Func<RealtimeMessage, Task> Handler);

        private readonly object _gate = new();
        private readonly RealtimeClientOptions _options;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly Func<double> _random;
        private readonly Dictionary<string, Active> _subscriptions = new();
        private readonly HashSet<string> _seen = new();
        private readonly Queue<string> _seenOrder = new();
        private RealtimeStatus _status = RealtimeStatus.Idle;
        private RealtimeError? _lastError;
        private IRealtimeSocket? _socket;
        private bool _ready;
        private int _generation;
        private int _attempt;
        private int _nextId = 1;
        private long? _lastSequence;
        private int _pendingPings;
        private readonly Queue<string> _outbox = new();
        private readonly List<long> _sentAt = new();
        private int _rateLimit = DefaultMessagesPerSecond;
        private bool _draining;
        private CancellationTokenSource _cts = new();
        private CancellationTokenSource? _readyCts;
        private int _closes;
        // Status changes are queued under the lock and delivered by FlushStatus outside it, in order.
        private readonly Queue<(RealtimeStatus Status, RealtimeError? Error)> _statusQueue = new();
        private bool _notifying;

        /// <summary>Connection state changes (with the error behind <see cref="RealtimeStatus.Error"/>).</summary>
        public event Action<RealtimeStatus, RealtimeError?>? OnStatusChange;
        /// <summary>Server error frames (<c>invalid_subscription</c>, <c>rate_limited</c>, ...) and handler exceptions.</summary>
        public event Action<RealtimeError>? OnError;
        /// <summary>Missed events cannot be replayed: reload state through REST.</summary>
        public event Action<RealtimeResumeGap>? OnResumeGap;

        /// <summary>Create a client around a ticket source.</summary>
        public RealtimeClient(RealtimeClientOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            if (options.GetTicket == null) throw new ArgumentException("GetTicket is required", nameof(options));
            _delay = options.Delay ?? Task.Delay;
            _random = options.Random ?? System.Random.Shared.NextDouble;
        }

        /// <summary>Current connection state.</summary>
        public RealtimeStatus Status { get { lock (_gate) return _status; } }

        /// <summary>The error behind <see cref="RealtimeStatus.Error"/>, if any.</summary>
        public RealtimeError? Error { get { lock (_gate) return _lastError; } }

        /// <summary>
        /// Subscribe for the signed-in end user. <paramref name="events"/> and <paramref name="accounts"/> are
        /// optional filters (null = all). Opens the socket if it is not open.
        /// </summary>
        public RealtimeSubscription Subscribe(IEnumerable<string>? events, IEnumerable<string>? accounts, Func<RealtimeMessage, Task> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            Active sub;
            bool connect = false, send = false;
            lock (_gate)
            {
                sub = new Active("s" + _nextId++, events?.ToList(), accounts?.ToList(), handler);
                _subscriptions[sub.Id] = sub;
                if (_ready) send = true;
                else if (_status is RealtimeStatus.Idle or RealtimeStatus.Closed or RealtimeStatus.Error)
                {
                    // Claim the connect now: a second Subscribe before the task runs must not open a second socket.
                    connect = true;
                    SetStatus(RealtimeStatus.Connecting, null);
                }
            }
            FlushStatus();
            if (send) SendSubscribe(sub);
            else if (connect) _ = Task.Run(Connect);
            return new RealtimeSubscription(sub.Id, () => Unsubscribe(sub.Id));
        }

        /// <summary>Subscribe with a synchronous handler.</summary>
        public RealtimeSubscription Subscribe(IEnumerable<string>? events, IEnumerable<string>? accounts, Action<RealtimeMessage> handler) =>
            Subscribe(events, accounts, m => { handler(m); return Task.CompletedTask; });

        /// <summary>Stop all subscriptions and close the socket.</summary>
        public void Close()
        {
            lock (_gate)
            {
                _subscriptions.Clear();
                CloseLocked();
            }
            FlushStatus();
        }

        /// <inheritdoc />
        public void Dispose() => Close();

        private void Unsubscribe(string id)
        {
            lock (_gate)
            {
                if (!_subscriptions.Remove(id)) return;
                if (_subscriptions.Count == 0) CloseLocked();
                else if (_ready) Send(new Dictionary<string, object?> { ["type"] = "unsubscribe", ["subscriptionId"] = id });
            }
            FlushStatus();
        }

        private void CloseLocked()
        {
            Teardown();
            _closes++;
            _attempt = 0;
            _lastSequence = null;
            _seen.Clear();
            _seenOrder.Clear();
            SetStatus(RealtimeStatus.Closed, null);
        }

        private void Teardown()
        {
            _generation++;
            _ready = false;
            _outbox.Clear();
            _sentAt.Clear();
            _rateLimit = DefaultMessagesPerSecond;
            _draining = false;
            _readyCts?.Cancel();
            _readyCts = null;
            _cts.Cancel();
            _cts = new CancellationTokenSource();
            var socket = _socket;
            _socket = null;
            if (socket == null) return;
            socket.OnMessage = null;
            socket.OnClose = null;
            try { socket.Close(1000); } catch (Exception) { /* already closed */ }
        }

        private void SetStatus(RealtimeStatus status, RealtimeError? error)
        {
            _lastError = error;
            if (status == _status && error == null) return;
            _status = status;
            _statusQueue.Enqueue((status, error));
        }

        /// <summary>Deliver queued status changes outside the lock; one thread at a time, in order.</summary>
        private void FlushStatus()
        {
            if (Monitor.IsEntered(_gate)) return; // the outermost caller delivers them
            lock (_gate)
            {
                if (_notifying) return; // the thread already delivering picks these up
                _notifying = true;
            }
            while (true)
            {
                (RealtimeStatus Status, RealtimeError? Error) next;
                lock (_gate)
                {
                    if (_statusQueue.Count == 0) { _notifying = false; return; }
                    next = _statusQueue.Dequeue();
                }
                try { OnStatusChange?.Invoke(next.Status, next.Error); } catch (Exception) { /* listener bug */ }
            }
        }

        private async Task Connect()
        {
            try { await ConnectCore().ConfigureAwait(false); }
            finally { FlushStatus(); }
        }

        private async Task ConnectCore()
        {
            int generation;
            CancellationToken token;
            lock (_gate)
            {
                if (_subscriptions.Count == 0) return;
                generation = ++_generation;
                token = _cts.Token;
                SetStatus(_attempt == 0 ? RealtimeStatus.Connecting : RealtimeStatus.Reconnecting, null);
            }
            RealtimeTicket ticket;
            try
            {
                ticket = await _options.GetTicket(token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                lock (_gate)
                {
                    if (generation == _generation) HandleTicketFailure(e);
                }
                return;
            }
            // The ticket goes in the first message, never in the URL (proxy and access logs).
            var url = new Uri(ticket.Url);
            IRealtimeSocket socket;
            lock (_gate)
            {
                if (generation != _generation) return;
                try
                {
                    socket = _options.SocketFactory?.Invoke() ?? new ClientWebSocketAdapter();
                }
                catch (Exception e)
                {
                    Fail(new RealtimeError(e.Message, "no_websocket", null, e));
                    return;
                }
                _socket = socket;
                socket.OnMessage = text => HandleMessage(socket, text);
                socket.OnClose = code =>
                {
                    lock (_gate)
                    {
                        if (!ReferenceEquals(_socket, socket)) return;
                        _socket = null;
                        HandleClose(code);
                    }
                    FlushStatus();
                };
                StartReadyTimeout(socket);
            }
            try
            {
                await socket.ConnectAsync(url, token).ConfigureAwait(false);
                await socket.SendAsync(JsonSerializer.Serialize(new Dictionary<string, object?> { ["type"] = "auth", ["ticket"] = ticket.Ticket })).ConfigureAwait(false);
            }
            catch (Exception)
            {
                lock (_gate)
                {
                    if (!ReferenceEquals(_socket, socket)) return;
                    _socket = null;
                    HandleClose(1006);
                }
            }
        }

        /// <summary>A server that accepts the socket but never connects or sends <c>ready</c> gets a fresh connection.</summary>
        private void StartReadyTimeout(IRealtimeSocket socket)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _readyCts = cts;
            var timeout = _options.ReadyTimeout ?? PingInterval + PingInterval;
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(timeout, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                lock (_gate)
                {
                    if (!ReferenceEquals(_socket, socket) || _ready) return;
                    ScheduleReconnect(false);
                }
                FlushStatus();
            });
        }

        private void HandleTicketFailure(Exception error)
        {
            HttpStatusCode? status = error switch
            {
                FinaticApiException api => api.StatusCode,
                HttpRequestException http => http.StatusCode,
                _ => null,
            };
            if (status is HttpStatusCode s && FatalTicketStatuses.Contains((int)s))
                Fail(new RealtimeError(error.Message, ((int)s).ToString(), null, error));
            else
                ScheduleReconnect(false);
        }

        private void HandleClose(int code)
        {
            _ready = false;
            if (code == 4400 || code == 4403)
            {
                Fail(new RealtimeError(
                    code == 4403 ? "No granted account left; run Finatic Connect again" : "Realtime connection closed for a malformed message",
                    code.ToString()));
            }
            else if (code == 1000)
            {
                Teardown();
                SetStatus(RealtimeStatus.Closed, null);
            }
            else
            {
                // 4401/4410 get a new ticket at once; everything else (including 4429) backs off.
                ScheduleReconnect((code == 4401 || code == 4410) && _attempt == 0);
            }
        }

        private void Fail(RealtimeError error)
        {
            Teardown();
            _attempt = 0;
            SetStatus(RealtimeStatus.Error, error);
        }

        private void ScheduleReconnect(bool immediate)
        {
            Teardown();
            var ceilingTicks = (long)Math.Min(BackoffMax.Ticks, BackoffBase.Ticks * Math.Pow(2, Math.Min(_attempt, 30)));
            var delay = immediate ? TimeSpan.Zero : TimeSpan.FromTicks((long)(_random() * ceilingTicks));
            _attempt++;
            SetStatus(RealtimeStatus.Reconnecting, null);
            var token = _cts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (delay > TimeSpan.Zero) await _delay(delay, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;
                    await Connect().ConfigureAwait(false);
                }
                catch (OperationCanceledException) { /* closed while waiting */ }
            });
        }

        private async Task HandleMessage(IRealtimeSocket socket, string text)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(text); }
            catch (JsonException) { return; }
            using (doc)
            {
                var frame = doc.RootElement;
                if (frame.ValueKind != JsonValueKind.Object || Str(frame, "type") is not string type) return;
                Func<Task>? send = null;
                Active? deliver = null;
                RealtimeMessage? message = null;
                List<Action> notify = new();
                int closes;
                lock (_gate)
                {
                    closes = _closes;
                    if (!ReferenceEquals(_socket, socket)) return;
                    switch (type)
                    {
                        case "ready": send = ReadyLocked(frame); break;
                        case "event": (deliver, message) = EventLocked(frame); break;
                        case "pong": _pendingPings = 0; break;
                        case "resume_gap": ResumeGapLocked(frame, notify); break;
                        case "error": ServerErrorLocked(frame, notify); break;
                    }
                }
                FlushStatus();
                if (send != null) await send().ConfigureAwait(false);
                foreach (var action in notify) { try { action(); } catch (Exception) { /* listener bug */ } }
                if (deliver != null && message != null)
                {
                    try
                    {
                        await deliver.Handler(message).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        // Not handled: the resume position and dedupe set stay as they were, so a resume can replay it.
                        EmitError(new RealtimeError(e.Message, "handler_error", deliver.Id, e));
                        return;
                    }
                    lock (_gate)
                    {
                        if (closes != _closes) return; // Close() reset the stream state meanwhile
                        MarkSeen(deliver.Id, message.EventId);
                        _lastSequence = Math.Max(_lastSequence ?? 0, message.Sequence);
                    }
                }
            }
        }

        private Func<Task> ReadyLocked(JsonElement frame)
        {
            _ready = true;
            _attempt = 0;
            _readyCts?.Cancel();
            _readyCts = null;
            var subs = _subscriptions.Values.ToList();
            var resumeFrom = _lastSequence;
            if (resumeFrom == null) _lastSequence = Num(frame, "latestSequence") ?? 0;
            _rateLimit = frame.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Object && Num(limits, "maxMessagesPerSecond") is long per && per > 0 && per <= int.MaxValue
                ? (int)per : DefaultMessagesPerSecond;
            var interval = Real(frame, "heartbeatSeconds") is double hb && hb > 0 ? TimeSpan.FromSeconds(hb) : PingInterval;
            StartPing(interval);
            var generation = _generation;
            return () =>
            {
                foreach (var sub in subs) SendSubscribe(sub);
                if (resumeFrom is long from) Send(new Dictionary<string, object?> { ["type"] = "resume", ["fromSequence"] = from });
                // Spec section 4: the status is `open` only after the subscribes and the resume are queued.
                lock (_gate)
                {
                    if (generation == _generation && _ready) SetStatus(RealtimeStatus.Open, null);
                }
                FlushStatus();
                return Task.CompletedTask;
            };
        }

        private (Active?, RealtimeMessage?) EventLocked(JsonElement frame)
        {
            // A malformed frame is ignored whole: it never moves the resume position.
            if (Num(frame, "sequence") is not long sequence || sequence < 0 || Str(frame, "subscriptionId") is not string subId
                || !frame.TryGetProperty("event", out var ev) || ev.ValueKind != JsonValueKind.Object) return (null, null);
            var message = _subscriptions.TryGetValue(subId, out var sub) ? new RealtimeMessage(sequence, subId, ev.Clone()) : null;
            if (sub == null || message == null || IsDuplicate(subId, message.EventId))
            {
                // Nothing to hand to a handler: the position moves on now.
                _lastSequence = Math.Max(_lastSequence ?? 0, sequence);
                return (null, null);
            }
            return (sub, message);
        }

        /// <summary>At-least-once delivery: an event already handled for this subscription. Events with no eventId are never deduped.</summary>
        private bool IsDuplicate(string subscriptionId, string? eventId) =>
            !string.IsNullOrEmpty(eventId) && _seen.Contains(subscriptionId + ":" + eventId);

        private void MarkSeen(string subscriptionId, string? eventId)
        {
            if (string.IsNullOrEmpty(eventId)) return;
            var key = subscriptionId + ":" + eventId;
            if (!_seen.Add(key)) return;
            _seenOrder.Enqueue(key);
            if (_seenOrder.Count > DedupeCapacity) _seen.Remove(_seenOrder.Dequeue());
        }

        private void ResumeGapLocked(JsonElement frame, List<Action> notify)
        {
            var earliest = frame.TryGetProperty("earliestSequence", out var e) ? e : default;
            if (Num(frame, "fromSequence") is not long from || Num(frame, "latestSequence") is not long latest
                || (earliest.ValueKind != JsonValueKind.Null && Num(frame, "earliestSequence") == null)) return;
            var gap = new RealtimeResumeGap("refresh_via_rest", from, earliest.ValueKind == JsonValueKind.Null ? null : Num(frame, "earliestSequence"), latest);
            // The app reloads state now; later resumes start from the live position.
            _lastSequence = Math.Max(_lastSequence ?? 0, gap.LatestSequence);
            notify.Add(() => OnResumeGap?.Invoke(gap));
        }

        private void ServerErrorLocked(JsonElement frame, List<Action> notify)
        {
            var code = Str(frame, "code") ?? "error";
            var requestId = Str(frame, "requestId");
            var rejected = requestId != null && _subscriptions.ContainsKey(requestId);
            var error = new RealtimeError(Str(frame, "message") ?? code, code, requestId);
            notify.Add(() => OnError?.Invoke(error));
            // It would be rejected again on every reconnect.
            if (rejected && code == "invalid_subscription") notify.Add(() => Unsubscribe(requestId!));
        }

        private void EmitError(RealtimeError error)
        {
            try { OnError?.Invoke(error); } catch (Exception) { /* listener bug */ }
        }

        private void SendSubscribe(Active sub)
        {
            var frame = new Dictionary<string, object?> { ["type"] = "subscribe", ["requestId"] = sub.Id, ["subscriptionId"] = sub.Id };
            if (sub.Events != null) frame["eventTypes"] = sub.Events;
            if (sub.Accounts != null) frame["accountIds"] = sub.Accounts;
            Send(frame);
        }

        /// <summary>Queue a frame behind the per-second send window; frames go out in order.</summary>
        private void Send(Dictionary<string, object?> frame)
        {
            IRealtimeSocket socket;
            lock (_gate)
            {
                if (_socket == null) return;
                socket = _socket;
                _outbox.Enqueue(JsonSerializer.Serialize(frame));
                if (_draining) return;
                _draining = true;
            }
            _ = Drain(socket);
        }

        private async Task Drain(IRealtimeSocket socket)
        {
            while (true)
            {
                string? text = null;
                var wait = TimeSpan.Zero;
                lock (_gate)
                {
                    if (!ReferenceEquals(_socket, socket)) return; // Teardown reset the queue and the flag
                    if (_outbox.Count == 0) { _draining = false; return; }
                    var now = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (_sentAt.Count >= _rateLimit && _sentAt[^_rateLimit] + PacingWindowTicks > now)
                        wait = TimeSpan.FromSeconds((double)(_sentAt[^_rateLimit] + PacingWindowTicks - now) / System.Diagnostics.Stopwatch.Frequency);
                    else
                    {
                        text = _outbox.Dequeue();
                        _sentAt.Add(now);
                        if (_sentAt.Count > _rateLimit) _sentAt.RemoveRange(0, _sentAt.Count - _rateLimit);
                    }
                }
                if (text == null) { await Task.Delay(wait).ConfigureAwait(false); continue; }
                try { await socket.SendAsync(text).ConfigureAwait(false); }
                catch (Exception) { /* a dead socket reports its close */ }
            }
        }

        private void StartPing(TimeSpan interval)
        {
            _pendingPings = 0;
            var generation = _generation;
            var token = _cts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        await _delay(interval, token).ConfigureAwait(false);
                        lock (_gate)
                        {
                            if (generation != _generation) return;
                            if (_pendingPings >= MaxMissedPongs) { ScheduleReconnect(false); }
                            else _pendingPings++;
                        }
                        FlushStatus();
                        if (generation != _generation) return;
                        Send(new Dictionary<string, object?> { ["type"] = "ping" });
                    }
                }
                catch (OperationCanceledException) { /* connection ended */ }
            });
        }

        private static string? Str(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static double? Real(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) ? n : null;

        private static long? Num(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
    }

    public sealed partial class FinaticServerClient
    {
        private RealtimeClient? _realtime;

        /// <summary>
        /// Realtime client for the current session (beta). Start a session first: the ticket route is
        /// session-scoped. The same instance is returned on later calls; it opens its socket on the first
        /// subscription and closes with the last.
        /// </summary>
        public RealtimeClient Realtime(RealtimeClientOptions? options = null)
        {
            if (_tokens.SessionId == null)
                throw new InvalidOperationException("finatic: session not started; call StartSessionAsync first");
            lock (_services)
            {
                if (_realtime != null) return _realtime;
                var api = _services.GetRequiredService<IRealtimeApi>();
                var opts = options ?? new RealtimeClientOptions();
                opts.GetTicket ??= async ct =>
                {
                    var response = await api.CreateRealtimeTicketAsync(cancellationToken: ct).ConfigureAwait(false);
                    var envelope = Ensure("create realtime ticket", response, response.Ok);
                    if (envelope.Error != null)
                        throw FinaticApiException.FromEnvelope("create realtime ticket", response.StatusCode, envelope.Error, envelope.TraceId, response.RawContent);
                    var data = envelope.Success?.Data;
                    if (data == null || string.IsNullOrEmpty(data.Ticket) || string.IsNullOrEmpty(data.Url))
                        throw new FinaticApiException("create realtime ticket", response.StatusCode, "invalid_response", "no ticket", envelope.TraceId, response.RawContent);
                    return new RealtimeTicket(data.Ticket, data.Url, new DateTimeOffset(data.ExpiresAt));
                };
                return _realtime = new RealtimeClient(opts);
            }
        }

        /// <summary>The environment (live or sandbox) this client sends as <c>X-Finatic-Environment</c>.</summary>
        public FinaticEnvironment Environment { get; private set; }
    }
}
