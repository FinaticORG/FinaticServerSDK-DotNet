# Changelog

## 0.11.0

### Features

- **spec:** regenerate from FinaticAPI 685fb72d5c0c

## 0.10.0

### Features

- **spec:** regenerate from FinaticAPI 6de5e3eb6fa5

### Fixes

- **spec:** accept a null order leg quantity (#99)

## 0.9.0

### Features

- **spec:** regenerate from FinaticAPI c932ec58fe04
- **spec:** regenerate from FinaticAPI eb5941eb6a24

## 0.8.0

### Features

- **spec:** regenerate from FinaticAPI 83e5ca10f0e2

## 0.7.0

### Features

- **spec:** regenerate from FinaticAPI d3de7052fb65 (#74)

## 0.6.0

### Features

- **spec:** regenerate from FinaticAPI 0876fb6c55d9
- **spec:** regenerate from FinaticAPI 82fae9500460

### Other changes

- re-pin sdk-tooling to 2fbe51f (#68)

## 0.5.0

### Breaking changes

- **realtime:** run the client against the shared protocol simulator; earliestSequence is nullable (SDK-F5 / SDK-CL15) (#47)

### Features

- **spec:** regenerate from FinaticAPI 4c04e6b51d19 (#60)
- **spec:** regenerate from FinaticAPI 236160a5eae0 (#53)
- **webhooks:** signature v2 (signed send time), multi-secret verify, drop summary events (#41)
- **spec:** regenerate from FinaticAPI 18aca0457a39
- **spec:** regenerate from FinaticAPI 8c5baeb53037
- **spec:** regenerate from FinaticAPI a48f378d79fa (#37)
- **spec:** regenerate from FinaticAPI 60f1d6f0f2dc (#35)
- **spec:** regenerate from FinaticAPI 8924fc98946d (#29)
- **spec:** regenerate from FinaticAPI 331e51abaa99 (#28)

### Fixes

- decimal-preserving JSON, Polly retry only with an Idempotency-Key, portable dotnet.sh (COV15-04/29, COV20-178) (#51)
- **realtime:** send ticket as first auth message, not in URL (OUT-20) (#46)
- realtime listeners outside the lock, ready timeout, handler-failure replay; typed pagination error; strict Retry-After; truncated error bodies; assetType wire values; coverage gate (COV15-11/15/16/17/18/19/20/23/29) (#50)

### Other changes

- Sync main into develop before release (12-21) (#61)
- add a hand-written branch coverage gate next to the line gate (COV-22) (#59)
- re-pin shared .github workflows to main d0e7a15 (#58)
- raise hand-written coverage gate 70 -> 91 (measured 93.5) (#57)
- structure cleanup (linguist-generated, hand-written table, workflow test out of tests/) (#56)
- **conformance:** run the shared pagination vectors (SDK-CL8) (#55)
- architecture overview, how we work, docs checklist (#54)
- **spec:** regenerate from API develop; drop grouped-sync decoder so verify accepts any validly signed body (COV15-03/07) (#49)
- **ci:** re-pin sdk-tooling to .github 6ba4153 (realtime conformance, gitleaks test-data allowlist) (#48)
- check the conformance vector copy in CI (conformance_dir) (#45)
- **conformance:** shared cross-SDK vectors + fixes (asset_types alias, error category/retryable) (#44)
- **tooling:** shared sdk-tooling, thin workflows, one release system (#43)
- the API contract is the one owner of this SDK's surface (#42)
- **spec:** fail curation if a broker-credential route or model survives
- **spec:** name analytics and holdings operations (#36)
- **spec-sync:** regenerate only when the FinaticAPI spec hash changed (#32)
- spec-sync starts CI, auto-merges and closes superseded regen PRs

### Notes

- **Fix (realtime):** `OnStatusChange` listeners run outside the client's lock (queued and delivered in order), so a slow listener no longer stalls pings, subscribes and reads, and a listener that waits on another thread using the client no longer deadlocks.
- **Fix (realtime):** a connection whose socket never connects or whose server never sends `ready` reconnects after `RealtimeClientOptions.ReadyTimeout` (default two heartbeats, 60 s) instead of staying `Connecting` forever.
- **Fix (realtime):** an event whose handler throws is reported through `OnError` and is not marked as handled: it does not move the resume position or enter the dedupe set, so a resume replays it (unless a later event is handled first). Events with an empty `eventId` are never de-duplicated.
- **BREAKING (pagination):** when `has_more` is true but the next token is missing, empty or already used (including A-B-A loops), or the offset does not advance, `PaginateAsync` and the `Iterate*Async` helpers throw the new `FinaticPaginationException` (`Code` is `PAGINATION_STALLED`) after the rows already fetched, instead of stopping silently with a truncated listing.
- **Fix (retry):** `Retry-After` accepts only delta-seconds (digits, optional fraction) or an HTTP-date. `NaN`, `Infinity`, signs and exponents fall back to the normal backoff, and a value beyond `TimeSpan`'s range no longer throws out of `SendAsync`: it counts as too long, so the response is returned.
- **Fix (errors):** a non-JSON error body (such as an HTML page) goes into `FinaticApiException.Message` truncated to 500 characters; `RawContent` still holds all of it. The invalid-portal-URL error no longer includes the URL, which carries a secret token.
- **Fix (errors):** HTTP 400 without an API code or category maps to `INTERNAL`, as in the shared error vectors and the Node and PHP SDKs (it was `VALIDATION`; 422 stays `VALIDATION`).
- **Fix (orders):** a known `assetType`/`asset_type` is sent as its lowercase wire value (uppercase aliases such as `OPTION` become `equity_option`, as in the Node SDK; unknown values pass through). An Event Contract order without `positionEffect` `open`/`close` throws `ArgumentException` before any request. New `FinaticServerClient.ToOrderAssetTypeWire()`. The order tests use the wire field names (`orderQty`, `action`, `price`).
- **Build:** CI gates hand-written (`Helpers/`) line coverage at 70% (`scripts/coverage_gate.py`), like PHP and Go. The assembly-wide CS8600/CS8602/CS8604 suppression is removed: the code builds without those warnings.
- **Feature (webhooks):** signature v2. `Finatic-Signature-Timestamp` + `Finatic-Signature-V2` sign `<send time>.<body>`; the replay window is measured on the signed send time (not the body `createdAt`), so late deliveries verify. v1-only deliveries still verify (no freshness check). `FinaticWebhooks.Verify` overloads take several secrets for rotation.
- **BREAKING (webhooks):** the summary events `account.orders.updated` and `account.transactions.updated` are no longer in the event catalog; use the per-item `order.*` / `account.transaction.created` events. `account.risk.updated` is now in the catalog.
- **Fix (webhooks):** `FinaticWebhooks.Verify` no longer rejects a validly signed delivery whose data shape is unknown. **BREAKING:** the API dropped grouped-sync summaries, so `DecodeGroupedSync`, `GroupedSyncEventResources` and `WebhookEvent.SyncSummary` are removed. Signature verification is unchanged.
- **Spec:** regenerated from FinaticAPI develop: adds `CreateConnectLink`, `RotateWebhookSecret`, `ResumeWebhookSubscription`, `ListWebhookRedeliveries`, `CreateWebhookRedelivery`, `GetWebhookRedelivery`. **BREAKING:** removes `CompanyApi` (mt-ingest-host) and `IterateAccountResourceAsync`, both removed from the API. List `meta` is the typed `PageMeta`; `FinaticServerClient.MetaOf(meta)` gives the map `ToPage` takes.
- **Fix (orders, decimals):** money, price and quantity never pass through a binary float on the wire (COV15-04, shared rule `sdk-conformance/decimal-rule.md`). `AccountOrderPayload.FromFields` (and so `PlaceOrderAsync`/`ModifyOrderAsync`) takes a `decimal` (`187.25m`, written as a JSON number with its exact digits), a decimal string, or, for compatibility, a `double`/`float`: a float is converted by its shortest round-trip digits (`0.1` is sent as `0.1`, never `0.1000000000000000055511`; `1e-7` as `0.0000001`) and sent as an exact JSON number. `NaN`/infinity throw `ArgumentException`. `FinaticDecimal.FromDouble/FromFloat` expose the conversion. Not breaking: no public type changed. REST models already used `decimal`; the generated model converters now also accept a decimal sent as a JSON string, and read numbers straight from the text. New public `FinaticDecimal.Get/TryGet/GetProperty` read `WebhookEvent.Data`, `RealtimeMessage.Event` and `AdditionalProperties` values as `decimal` (number or string) without a `double`. No other public type changed (webhook and realtime payloads were already `JsonElement`, which keeps the raw digits).
- **Fix (retry):** the generated Polly extension `AddRetryPolicy` (`IHttpClientBuilderExtensions`) retried every transient failure including POST without a key. It now retries only GET/HEAD/OPTIONS, or a write carrying a non-empty `Idempotency-Key`, the same rule as `FinaticRetryHandler` and the shared `retry.json` (COV15-29). Fixed in the generator template (`templates/`, `templateDir` in `config/openapi-generator.yaml`), not in the generated file.
- **Build:** `scripts/dotnet.sh` defaults its NuGet cache to `<repo>/build/cache` (was a host-specific path) and passes the command to the container as an argument instead of splicing it into the shell text (COV20-178).
- **BREAKING (realtime):** `RealtimeResumeGap.EarliestSequence` is now `long?` (null when the server holds no events) instead of `long`: a source and binary change for callers. Mark the next version as breaking.

## 0.4.1

### Fixes

- **sdk:** read the field from details.errors[].loc; correct the README order sample

## 0.4.0

### Features

- **sdk:** helper-layer parity (typed errors, generic pagination, realtime beta, cancel + idempotency key)

## 0.3.0

### Features

- **spec:** regenerate from FinaticAPI 3c69819a995e

## 0.2.0

### Features

- **spec:** regenerate from FinaticAPI 6e52f604; infer environment from the API key prefix

### Fixes

- **mock:** mock accounts carry the now-required syncStatus
- **ci:** remove unconditional dependency auto-enable (#9)
- **ci:** stage release and spec-sync changes with plain git add -A

## 0.1.0

First release of the .NET server SDK, at parity with the Python and Node
server SDKs. Licensed under the Apache License, Version 2.0.

### Features

- Generated client (`generichost`) for the curated FinaticAPI server surface
  (38 operations: sessions, accounts, orders, fills, positions, balances,
  transactions, account grants, integrations, user lifecycle, webhook
  subscriptions) from FinaticORG/FinaticAPI@fd1d64a with openapi-generator
  7.18.0.
- `FinaticServerClient` with `GetTokenAsync`, `StartSessionAsync` (reports
  `Authenticated`, `Status`, `ProvidedUserIdRejected`,
  `PortalConnectionManagementPending`), `GetPortalUrlAsync` with Connect
  options, and per-client API key and session auth for every generated API.
- `FinaticWebhooks.Verify`: HMAC-SHA256 over the raw body
  (`Finatic-Signature` / `X-Finatic-Signature: sha256=<hex>`), constant-time
  compare, replay window on the signed `createdAt` (`toleranceSeconds`,
  300 by default; `null` or `0` skips it), stable
  failure reasons, grouped-sync summaries decoded into `SyncSummary`, newer
  event types accepted. Verified against the sender-signed fixtures shared
  with the Python and Node SDKs.
- `FinaticRetryHandler`: retries idempotent requests (GET/HEAD/OPTIONS, writes
  with an `Idempotency-Key`) on 429/502/503/504 and connection errors,
  full-jitter backoff, `Retry-After` honored up to 60 s. `MaxRetries` /
  `FINATIC_MAX_RETRIES`.
- `IAsyncEnumerable` iterators: `IterateOrdersAsync`, `IteratePositionsAsync`,
  `IterateBalancesAsync`, `IterateTransactionsAsync`,
  `IterateAccountResourceAsync` (page tokens) and `IterateOrderFillsAsync`
  (offsets).
- `PlaceOrderAsync` / `ModifyOrderAsync` taking broker-specific fields and a
  required idempotency key; `AccountOrderPayload.FromFields`.
- `X-Finatic-SDK: Finatic.Server/<version>` on every request.
- Releases publish to nuget.org with Trusted Publishing (OIDC); no stored key.

### Fixes

- Scalar unions in responses (order status, quantities, prices, security id
  types, ...) are read and written as the JSON strings/numbers the API sends;
  the generator's converters only accepted JSON objects for them.
- Generated object models read and write `AdditionalProperties`. The
  generator's converters dropped them, so order bodies lost every field but
  `finaticInstrumentId`/`instrumentId` (`symbol`, `side`, `orderType`,
  `quantity`, provider-specific fields) and responses lost undeclared fields.
