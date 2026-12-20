# Changelog

## Unreleased

- **Fix (webhooks):** `FinaticWebhooks.Verify` no longer rejects a validly signed delivery whose data shape is unknown. **BREAKING:** the API dropped grouped-sync summaries, so `DecodeGroupedSync`, `GroupedSyncEventResources` and `WebhookEvent.SyncSummary` are removed. Signature verification is unchanged.
- **Spec:** regenerated from FinaticAPI develop: adds `CreateConnectLink`, `RotateWebhookSecret`, `ResumeWebhookSubscription`, `ListWebhookRedeliveries`, `CreateWebhookRedelivery`, `GetWebhookRedelivery`. **BREAKING:** removes `CompanyApi` (mt-ingest-host) and `IterateAccountResourceAsync`, both removed from the API. List `meta` is the typed `PageMeta`; `FinaticServerClient.MetaOf(meta)` gives the map `ToPage` takes.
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
