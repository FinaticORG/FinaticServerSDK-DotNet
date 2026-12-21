# Finatic Server SDK (.NET)

.NET SDK for embedding Finatic in **your backend**. Keep the company API key
on the server. Mint a 90-second one-time token for a Client SDK (browser or
mobile), or start a session and redirect to Connect.

## Install

```bash
dotnet add package Finatic.Server
```

Targets .NET 8 (`net8.0`). Releases are published to nuget.org with Trusted
Publishing; every release also attaches the `.nupkg` to its GitHub release.

## Create a client

```csharp
using Finatic.Server;
using Finatic.Server.Model;

using var client = new FinaticServerClient(
    Environment.GetEnvironmentVariable("FINATIC_API_KEY")!,
    new FinaticClientOptions { Environment = FinaticEnvironment.Sandbox });

// Client SDK (browser/mobile): 90-second token. Never send the API key to a device.
var token = await client.GetTokenAsync();

// Redirect flow: start a session first (GetPortalUrlAsync requires it).
await client.StartSessionAsync();
var portalUrl = await client.GetPortalUrlAsync(new PortalOptions { Mode = "dark" });

// After account.grant.created, start a session for that portal user, then read.
var session = await client.StartSessionAsync("user-from-connect-onSuccess");
if (!session.Authenticated) throw new InvalidOperationException($"session is {session.Status}");
var accounts = (await client.Accounts.ListAccountsAsync()).Ok()?.Success?.Data;
await foreach (var position in client.IteratePositionsAsync(accountId))
{
    Console.WriteLine(position.SecurityId);
}
```

Runnable versions: [`examples/Quickstart`](examples/Quickstart/Program.cs) and
[`examples/Webhook`](examples/Webhook/Program.cs) (ASP.NET Core minimal API).

## Sandbox vs live

`Environment = FinaticEnvironment.Sandbox` selects Finatic synthetic data
(`fntc_sandbox_` keys). Broker paper/sim accounts stay `Live`. If you do not set it, the client
infers it: `FINATIC_API_ENVIRONMENT` if set, otherwise sandbox for `fntc_sandbox_` keys and live
for everything else. An explicit value always wins. `client.Environment` shows what was chosen,
and it is sent as `X-Finatic-Environment` on every request.

## Auth model

| Credential | Where it lives | Used for |
|------------|----------------|----------|
| Company API key (`x-api-key`) | Your backend only | `GetTokenAsync`, `StartSessionAsync`, company session routes (`client.Sessions`) |
| One-time token | Handed to a Client SDK, 90-second TTL | `POST /api/v1/session/start` |
| Session id (`x-session-id`) | Held by the client after `StartSessionAsync` | Account-scoped reads and orders |

`StartSessionAsync` reports `Authenticated` separately from success: account
reads need an `Active` session that carries the server-authoritative user id.
The result also exposes `Status`, `ProvidedUserIdRejected` and
`PortalConnectionManagementPending`.

Every generated operation is available on the client: `client.Accounts`,
`client.AccountGrants`, `client.Session`, `client.Sessions`,
`client.Integrations`, `client.UserLifecycle`, `client.Webhooks`. They
authenticate with the client's API key and current session automatically. One
client holds one session at a time; use one client per end-user session (or
`SetSession(id)` to switch). Order commands take an `Idempotency-Key`; set one
so the call is safe to retry. Generated calls return the raw response
(`IsOk`, `Ok()`, `StatusCode`, `RawContent`) rather than throwing.

## Place an order (idempotency key)

Fetch the broker schema (`client.Accounts.GetOrderSchemasAsync`), then send an
idempotent command. The order is the broker-specific payload; every field is
sent as given, including provider-specific ones:

```csharp
var result = await client.PlaceOrderAsync(accountId, new Dictionary<string, object?>
{
    ["symbol"] = "AAPL", ["assetType"] = "equity", ["orderType"] = "market",
    ["action"] = "buy", ["orderQty"] = 1m, ["limitPrice"] = 187.25m, ["timeInForce"] = "day",
}, idempotencyKey: orderKey); // orderKey = FinaticServerClient.NewIdempotencyKey(), stored with your order intent
Console.WriteLine($"{result.Accepted} {result.Order.OrderId}");
```

`ModifyOrderAsync(accountId, orderId, fields, idempotencyKey)` and
`CancelOrderAsync(accountId, orderId, idempotencyKey)` work the same way. The
idempotency key is required (an empty one throws before any request) and is sent
as `Idempotency-Key`; it is also what lets the retry layer resend the write.
`FinaticServerClient.NewIdempotencyKey()` makes a fresh one: store it with your
order intent and reuse it when you retry. Prices and quantities are `decimal` (`187.25m`) or a decimal string; a `double`/`float` is still accepted and sent as its shortest round-trip digits (`0.1` is sent as `0.1`), but build sums with `decimal` (`0.1 + 0.2` as doubles is `0.30000000000000004`). Read untyped money (webhook `Data`, realtime `Event`) with `FinaticDecimal.Get(element)`, never `GetDouble()`. The SDK wraps the fields as `{"order": {...}}` on the wire. To call
the generated `client.Accounts.PlaceOrderAsync` directly, build the body with
`AccountOrderPayload.FromFields(fields)`. Fields the generated models do not
declare are kept in `AdditionalProperties` on both requests and responses
(for example provider-specific order fields).

## Embed Connect

Connect is the hosted flow at `finatic.dev/connect`. `GetPortalUrlAsync`
returns the URL for the current session; `PortalOptions` sets
`Theme`/`CustomTheme`, `Brokers`, `Kind` (`broker`/`exchange`),
`AssetClasses`, `Capabilities`, `Stage`, `Email` and `Mode`. Treat the full URL
as secret. Wait for the `account.grant.created` webhook (or poll accounts on an
active session) before account-scoped reads.

## Verify a webhook

Every delivery carries a v2 signature: `Finatic-Signature-Timestamp` (Unix
seconds of the send attempt) and `Finatic-Signature-V2: v2=<hex>`, an
HMAC-SHA256 over `<timestamp>.<raw body>` keyed with your endpoint's signing
secret as given (its UTF-8 bytes; do not hex-decode it). The v1 header
`Finatic-Signature: sha256=<hex>` (HMAC over the raw body) is still sent, and
every header is mirrored as `X-Finatic-*`. `FinaticWebhooks.Verify` checks the
signature in constant time (`CryptographicOperations.FixedTimeEquals`), checks the
signed send time against a replay window (`toleranceSeconds`, default 300), and
returns the decoded event:

```csharp
using var buffer = new MemoryStream();
await request.Body.CopyToAsync(buffer); // raw bytes, before any JSON parsing
try
{
    var ev = FinaticWebhooks.Verify(buffer.ToArray(),
        request.Headers.Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key, h.Value.Select(v => v ?? ""))),
        Environment.GetEnvironmentVariable("FINATIC_WEBHOOK_SECRET")!);
    if (AlreadyProcessed(ev.EventId)) return Results.Ok();
    Console.WriteLine($"{ev.EventType} {ev.EventId}");
}
catch (WebhookVerificationException e)
{
    return Results.BadRequest(e.Reason); // e.g. signature_mismatch
}
```

- Pass the raw body (`byte[]` or the exact `string`), never a re-serialized
  object: re-serializing cannot reproduce the signed bytes. Header names are
  matched case-insensitively; a `Dictionary<string, string>` overload exists.
- **Deduplicate on `EventId`.** Delivery is at-least-once: retries and
  redeliveries send the same `eventId` and `createdAt`.
- **Replay window.** Measured on the signed send time (`Finatic-Signature-Timestamp`),
  never on the event's `createdAt`, so a late or backlog delivery after your outage
  still verifies. Pass `toleranceSeconds: null` (or `0`) to skip it (manual redelivery)
  and rely on `EventId` deduplication. A delivery with only the v1 header is verified
  without a freshness check. The `Finatic-Timestamp` header is the event time and is
  unsigned.
- **Secret rotation.** Pass a list of secrets (`FinaticWebhooks.Verify(body, headers, new[] { newSecret, oldSecret })`);
  a delivery signed by any of them is accepted.
- Failure reasons (`WebhookVerificationException.Reason`) are stable:
  `missing_signature`, `invalid_signature_format`, `signature_mismatch`,
  `invalid_payload`, `timestamp_outside_tolerance`.
- An `eventType` newer than this SDK is accepted (`ev.IsKnownEventType` is
  then false); unknown top-level fields are kept in `AdditionalProperties`,
  and `ev.Data` is the body data whatever its shape.
  There are no summary events: one webhook per order (`order.*`), and the first sync sends `account.sync.succeeded`.

The tests verify deliveries signed by the Finatic webhook sender
(`tests/fixtures/webhook-signature-fixtures.json`, shared byte-for-byte with all
server SDKs).

## Errors and retries

The helper methods throw `FinaticApiException` for non-success statuses and
error envelopes: `StatusCode`, `Code`, `ApiMessage`, `Field` (the offending
field, when the API names one), `TraceId`, `Details` (the raw `error.details`),
`RetryAfter` and `RawContent`. Network failures and non-JSON bodies surface as
the same type.

Requests are retried on 429/502/503/504 and connection errors
(`HttpRequestException`, HttpClient timeouts): GET/HEAD/OPTIONS always, writes
only when they carry an `Idempotency-Key`. Writes without one are never
retried. Backoff is exponential with full jitter (0.5 s base, 8 s cap) and
`Retry-After` is honored up to 60 seconds; a longer `Retry-After` returns the
response. Configure with `FinaticClientOptions.MaxRetries` or
`FINATIC_MAX_RETRIES` (default 3; `0` disables). The policy lives in
`FinaticRetryHandler`, a `DelegatingHandler` you can reuse; your own
`PrimaryHandler` is wrapped, not replaced.

## Paginate

```csharp
await foreach (var order in client.IterateOrdersAsync(accountId))
{
    Console.WriteLine(order.OrderId);
}
```

`IterateOrdersAsync`, `IteratePositionsAsync`, `IterateBalancesAsync` and
`IterateTransactionsAsync` follow
`meta.next_page_token`; `IterateOrderFillsAsync` follows `meta.next_offset`.
Iteration stops on a repeated token or a non-advancing offset, and an API
error throws `FinaticApiException`.

For any other generated list call, use the generic helper. Fetch one page per
request with the generated method and turn it into a page with `ToPage`
(rows from `success.data`, meta from `success.meta`); it follows
`meta.next_page_token` or `meta.next_offset` lazily:

```csharp
await foreach (var order in FinaticPagination.PaginateAsync<FDXBrokerOrder>(async (req, ct) =>
{
    var r = await client.Accounts.ListOrdersAsync(accountId, pageToken: req.PageToken is { } t ? new(t) : default, cancellationToken: ct);
    return FinaticServerClient.ToPage<FDXBrokerOrderListEnvelope, FDXBrokerOrder>(
        "list orders", r, r.Ok, e => e.Error, e => e.TraceId, e => e.Success?.Data, e => FinaticServerClient.MetaOf(e.Success?.Meta));
}))
{
    Console.WriteLine(order.OrderId);
}
```

## Realtime (beta)

Realtime is rolling out and may not be enabled on every environment yet. Keep
webhooks for your backend and REST for the first load and for recovery after a
resume gap. It needs a started session (the ticket route is session-scoped):

```csharp
await client.StartSessionAsync(portalUserId);
var realtime = client.Realtime();
realtime.OnResumeGap += gap => Console.WriteLine("reload state through REST");
realtime.OnError += e => Console.WriteLine(e.Message);
var subscription = realtime.Subscribe(events: new[] { "order.created" }, accounts: null,
    async message => Console.WriteLine($"{message.Sequence} {message.EventType}"));
// ...
subscription.Unsubscribe(); // the socket closes with the last subscription
```

The client fetches a one-time ticket on every connect, pings on the server's
heartbeat, reconnects with backoff (a new ticket each time), resumes from the
last sequence, and drops duplicate events. `Status` and `OnStatusChange` report
`Idle`, `Connecting`, `Open`, `Reconnecting`, `Closed` or `Error`. The socket is
`System.Net.WebSockets.ClientWebSocket` behind `IRealtimeSocket`.

## SDK identification

Each request sends `X-Finatic-SDK: Finatic.Server/<version>` so Finatic can
tell which SDK versions are in use. It carries no user data.

## Package layout

| Path | Role |
|------|------|
| `src/Finatic.Server/Helpers/` | Hand-written client, retry handler, iterators, webhook verification (`*.g.cs` there are generated from the spec by scripts) |
| `src/Finatic.Server/{Api,Client,Model,Extensions}/` | Generated from the FinaticAPI OpenAPI contract (openapi-generator 7.18.0, `generichost`) |
| `spec/` | Pinned FinaticAPI artifact (+ sha256 provenance) and the curated server spec |
| `scripts/` | `generate.sh`, `tooling.sh` (shared sdk-tooling: curate, drift, pull, version, changelog) |

## Hand-written vs generated files

| Kind | Files |
|------|-------|
| Hand-written (edit these) | `src/Finatic.Server/Helpers/*.cs` except `*.g.cs`: `FinaticServerClient`, `FinaticRetryHandler`, `FinaticPagination`, `FinaticOrders`, `FinaticRealtime`, `FinaticRealtimeSocket`, `FinaticWebhooks`, `FinaticApiException`, `FinaticDecimal`, `FinaticJson`, `AdditionalPropertiesConverter`, `PrimitiveUnionConverter`, `SdkInfo`, `AccountOrderPayload.Fields.cs` |
| Generated from the FinaticAPI OpenAPI contract (do not edit; regenerate with `scripts/generate.sh`) | `src/Finatic.Server/{Api,Client,Model,Extensions}/**`, `Helpers/*.g.cs` (generated by `scripts/`) |
| Pinned spec | `spec/` (artifact, provenance, curated server spec) |

`.gitattributes` marks the generated paths `linguist-generated`, so GitHub collapses them in diffs and leaves them out of language statistics. Keep it in step with this table when generated paths change.

## Common commands

| Task | Command |
|------|---------|
| Test | `dotnet test tests/Finatic.Server.Tests` |
| Regenerate | `scripts/generate.sh` (needs Docker) |
| Drift check | `scripts/tooling.sh check_drift` |
| Smoke vs mock | `mock/run.sh server && dotnet run --project examples/Smoke` |

## Documentation

- Quick start: https://finatic.dev/docs/quick-start/quick-start
- Embed Connect: https://finatic.dev/docs/quick-start/account-grants
- API reference: https://finatic.dev/docs/api-reference
- OpenAPI: https://finatic.dev/openapi.json
- Python SDK: https://github.com/FinaticORG/FinaticServerSDK-Python
- Node SDK: https://github.com/FinaticORG/FinaticServerSDK-Node

## License

Licensed under the [Apache License, Version 2.0](LICENSE). See [NOTICE](NOTICE).
The license covers this SDK only; use of the Finatic API and service is subject
to Finatic's terms of service.
