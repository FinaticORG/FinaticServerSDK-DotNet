// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Finatic.Server
{
    /// <summary>A webhook delivery failed verification; <see cref="Reason"/> is a stable code.</summary>
    public sealed class WebhookVerificationException : Exception
    {
        /// <summary>Signature header missing.</summary>
        public const string MissingSignature = "missing_signature";
        /// <summary>Signature header is not sha256=&lt;64 hex&gt; / v2=&lt;64 hex&gt;, or the v2 headers are partial or malformed.</summary>
        public const string InvalidSignatureFormat = "invalid_signature_format";
        /// <summary>HMAC does not match.</summary>
        public const string SignatureMismatch = "signature_mismatch";
        /// <summary>Signed body is not a valid webhook payload.</summary>
        public const string InvalidPayload = "invalid_payload";
        /// <summary>Kept for compatibility; no longer raised (freshness uses the signed send time).</summary>
        public const string MissingTimestamp = "missing_timestamp";
        /// <summary>The signed send time is outside the replay window.</summary>
        public const string TimestampOutsideTolerance = "timestamp_outside_tolerance";

        /// <summary>Stable failure code.</summary>
        public string Reason { get; }

        /// <summary>Create the exception.</summary>
        public WebhookVerificationException(string reason, string message) : base($"finatic webhook: {reason}: {message}")
        {
            Reason = reason;
        }
    }

    /// <summary>The <c>resource</c> of a webhook event.</summary>
    public sealed record WebhookResource(string ResourceType, string ResourceId, string? AccountId, string? GrantId);

    /// <summary>A verified webhook delivery.</summary>
    public sealed class WebhookEvent
    {
        /// <summary>Delivery id; deduplicate on it.</summary>
        public string EventId { get; init; } = "";
        /// <summary>Event type (may be newer than this SDK; see <see cref="IsKnownEventType"/>).</summary>
        public string EventType { get; init; } = "";
        /// <summary>Event time from the signed body (informational; not used for freshness).</summary>
        public DateTimeOffset CreatedAt { get; init; }
        /// <summary>Company account id.</summary>
        public string CompanyAccountId { get; init; } = "";
        /// <summary>live or sandbox.</summary>
        public string Environment { get; init; } = "";
        /// <summary>Account id, when account-scoped.</summary>
        public string? AccountId { get; init; }
        /// <summary>Grant id, when grant-scoped.</summary>
        public string? GrantId { get; init; }
        /// <summary>Payload schema version.</summary>
        public string? SchemaVersion { get; init; }
        /// <summary>Resource the event is about.</summary>
        public WebhookResource Resource { get; init; } = null!;
        /// <summary>Event data (JSON object, or default when absent).</summary>
        public JsonElement Data { get; init; }
        /// <summary>Top-level fields this SDK does not model (kept for forward compatibility).</summary>
        public IReadOnlyDictionary<string, JsonElement> AdditionalProperties { get; init; } = new Dictionary<string, JsonElement>();
        /// <summary>The exact body that was verified.</summary>
        public string Raw { get; init; } = "";
        /// <summary>Whether <see cref="EventType"/> is in this SDK's contract.</summary>
        public bool IsKnownEventType => FinaticWebhooks.KnownEventTypes.Contains(EventType);
    }

    /// <summary>
    /// Verify Finatic webhook deliveries. Finatic signs each delivery two ways.
    /// v1: <c>Finatic-Signature: sha256=&lt;hex&gt;</c>, HMAC-SHA256 over the exact raw body.
    /// v2: <c>Finatic-Signature-Timestamp</c> (Unix seconds of the send attempt) and
    /// <c>Finatic-Signature-V2: v2=&lt;hex&gt;</c>, HMAC-SHA256 over <c>&lt;timestamp&gt;.&lt;raw body&gt;</c>,
    /// so the replay window is measured on the signed send time and never on the event time.
    /// Every header is mirrored as <c>X-Finatic-*</c>. During a secret rotation the sender lists one
    /// signature per active secret, comma-separated; pass all active secrets to accept any.
    /// <c>Finatic-Timestamp</c> (event time) is unsigned and ignored. A v1-only delivery verifies
    /// without a freshness check. Delivery is at-least-once: deduplicate on <c>eventId</c>.
    /// </summary>
    public static partial class FinaticWebhooks
    {
        /// <summary>Default replay window in seconds (same as the other server SDKs).</summary>
        public const double DefaultToleranceSeconds = 300;

        /// <summary>v1 signature headers, checked in order (case-insensitive).</summary>
        public static readonly IReadOnlyList<string> SignatureHeaders = new[] { "Finatic-Signature", "X-Finatic-Signature" };

        /// <summary>v2 send-time (Unix seconds) headers, checked in order.</summary>
        public static readonly IReadOnlyList<string> SignatureTimestampHeaders = new[] { "Finatic-Signature-Timestamp", "X-Finatic-Signature-Timestamp" };

        /// <summary>v2 signature headers, checked in order.</summary>
        public static readonly IReadOnlyList<string> SignatureV2Headers = new[] { "Finatic-Signature-V2", "X-Finatic-Signature-V2" };

        private static readonly Regex UnixSeconds = new("^[0-9]{1,12}$", RegexOptions.Compiled);
        private static readonly Regex HexSha256 = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);
        private static readonly string[] KnownFields =
            { "eventId", "eventType", "createdAt", "companyAccountId", "environment", "accountId", "grantId", "schemaVersion", "resource", "data" };

        /// <summary>
        /// Whether <paramref name="signatureHeader"/> (sha256=&lt;hex&gt;) matches
        /// HMAC-SHA256(secret, rawBody), in constant time. v1 only; does not check the replay
        /// window; prefer <see cref="Verify(byte[], IEnumerable{KeyValuePair{string, IEnumerable{string}}}, string, double?, DateTimeOffset?)"/>.
        /// </summary>
        public static bool VerifySignature(ReadOnlySpan<byte> rawBody, string? signatureHeader, string secret)
        {
            if (string.IsNullOrEmpty(secret) || signatureHeader == null) return false;
            var header = signatureHeader.Trim();
            if (!header.StartsWith("sha256=", StringComparison.Ordinal)) return false;
            var hex = header.Substring(7);
            if (!HexSha256.IsMatch(hex)) return false;
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), rawBody);
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hex), expected);
        }

        /// <summary>Verify a delivery given a raw string body (encoded as UTF-8) and simple headers.</summary>
        public static WebhookEvent Verify(string rawBody, IEnumerable<KeyValuePair<string, string>> headers, string secret,
            double? toleranceSeconds = DefaultToleranceSeconds, DateTimeOffset? now = null) =>
            Verify(Encoding.UTF8.GetBytes(rawBody), Wrap(headers), new[] { secret }, toleranceSeconds, now);

        /// <summary>Verify a delivery given raw body bytes and simple headers.</summary>
        public static WebhookEvent Verify(byte[] rawBody, IEnumerable<KeyValuePair<string, string>> headers, string secret,
            double? toleranceSeconds = DefaultToleranceSeconds, DateTimeOffset? now = null) =>
            Verify(rawBody, Wrap(headers), new[] { secret }, toleranceSeconds, now);

        /// <summary>Secret-rotation form: accept a delivery signed by any of <paramref name="secrets"/> (string body, simple headers).</summary>
        public static WebhookEvent Verify(string rawBody, IEnumerable<KeyValuePair<string, string>> headers, IEnumerable<string> secrets,
            double? toleranceSeconds = DefaultToleranceSeconds, DateTimeOffset? now = null) =>
            Verify(Encoding.UTF8.GetBytes(rawBody), Wrap(headers), secrets, toleranceSeconds, now);

        /// <summary>Secret-rotation form: accept a delivery signed by any of <paramref name="secrets"/> (byte body, simple headers).</summary>
        public static WebhookEvent Verify(byte[] rawBody, IEnumerable<KeyValuePair<string, string>> headers, IEnumerable<string> secrets,
            double? toleranceSeconds = DefaultToleranceSeconds, DateTimeOffset? now = null) =>
            Verify(rawBody, Wrap(headers), secrets, toleranceSeconds, now);

        /// <summary>Single-secret form of <see cref="Verify(byte[], IEnumerable{KeyValuePair{string, IEnumerable{string}}}, IEnumerable{string}, double?, DateTimeOffset?)"/>.</summary>
        public static WebhookEvent Verify(byte[] rawBody, IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers, string secret,
            double? toleranceSeconds = DefaultToleranceSeconds, DateTimeOffset? now = null)
        {
            if (string.IsNullOrEmpty(secret)) throw new ArgumentException("the endpoint signing secret is required", nameof(secret));
            return Verify(rawBody, headers, new[] { secret }, toleranceSeconds, now);
        }

        private static IEnumerable<KeyValuePair<string, IEnumerable<string>>> Wrap(IEnumerable<KeyValuePair<string, string>> headers) =>
            headers.Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key, new[] { h.Value }));

        /// <summary>
        /// Verify a Finatic webhook delivery and return the decoded event.
        /// <paramref name="rawBody"/> must be the request body exactly as received.
        /// Headers are matched case-insensitively (works with HttpRequestHeaders and
        /// ASP.NET Core's IHeaderDictionary via a Select). With the v2 headers the
        /// signature covers <c>&lt;Finatic-Signature-Timestamp&gt;.&lt;body&gt;</c> and
        /// <paramref name="toleranceSeconds"/> (default 300) bounds |now - send time| on that
        /// signed header only, never the body's createdAt; <c>null</c> or <c>0</c> skips the
        /// window (manual redeliveries; dedupe on eventId either way). A v1-only delivery is
        /// verified without a freshness check. <paramref name="secrets"/> are the active endpoint
        /// secrets (more than one only during a rotation); any match is accepted.
        /// </summary>
        /// <exception cref="WebhookVerificationException">Verification failed; see Reason.</exception>
        public static WebhookEvent Verify(byte[] rawBody, IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers, IEnumerable<string> secrets,
            double? toleranceSeconds = DefaultToleranceSeconds, DateTimeOffset? now = null)
        {
            if (rawBody == null) throw new ArgumentNullException(nameof(rawBody));
            var active = (secrets ?? Array.Empty<string>()).Where(x => !string.IsNullOrEmpty(x)).ToList();
            if (active.Count == 0) throw new ArgumentException("the endpoint signing secret is required", nameof(secrets));

            var headerList = headers?.ToList() ?? new List<KeyValuePair<string, IEnumerable<string>>>();
            string? First(IReadOnlyList<string> names)
            {
                foreach (var name in names)
                {
                    var value = headerList.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
                        .SelectMany(h => h.Value ?? Array.Empty<string>())
                        .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                    if (value != null) return value.Trim();
                }
                return null;
            }
            var tsText = First(SignatureTimestampHeaders);
            var v2Text = First(SignatureV2Headers);
            var v1Text = First(SignatureHeaders);

            if (tsText != null && v2Text != null)
            {
                if (!UnixSeconds.IsMatch(tsText))
                    throw new WebhookVerificationException(WebhookVerificationException.InvalidSignatureFormat, "Finatic-Signature-Timestamp must be Unix seconds");
                var sigs = ParseSignatures(v2Text, "v2=");
                if (sigs == null)
                    throw new WebhookVerificationException(WebhookVerificationException.InvalidSignatureFormat, "Finatic-Signature-V2 must be v2=<64 hex>[,v2=<64 hex>...]");
                var prefix = Encoding.UTF8.GetBytes(tsText + ".");
                var signed = new byte[prefix.Length + rawBody.Length];
                Buffer.BlockCopy(prefix, 0, signed, 0, prefix.Length);
                Buffer.BlockCopy(rawBody, 0, signed, prefix.Length, rawBody.Length);
                if (!AnyMatches(signed, sigs, active))
                    throw new WebhookVerificationException(WebhookVerificationException.SignatureMismatch, "webhook signature does not match");
                var window = toleranceSeconds ?? 0;
                if (window > 0)
                {
                    var sent = long.Parse(tsText, CultureInfo.InvariantCulture);
                    var skew = Math.Abs((now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() - sent);
                    if (skew > window)
                        throw new WebhookVerificationException(WebhookVerificationException.TimestampOutsideTolerance,
                            string.Format(CultureInfo.InvariantCulture, "webhook send time is {0:0}s from now (tolerance {1:0}s)", skew, window));
                }
            }
            else if (tsText != null || v2Text != null)
            {
                throw new WebhookVerificationException(WebhookVerificationException.InvalidSignatureFormat,
                    "Finatic-Signature-Timestamp and Finatic-Signature-V2 must be sent together");
            }
            else if (v1Text != null)
            {
                var sigs = ParseSignatures(v1Text, "sha256=");
                if (sigs == null)
                    throw new WebhookVerificationException(WebhookVerificationException.InvalidSignatureFormat, "Finatic-Signature must be sha256=<hex>");
                if (!AnyMatches(rawBody, sigs, active))
                    throw new WebhookVerificationException(WebhookVerificationException.SignatureMismatch, "webhook signature does not match");
            }
            else
            {
                throw new WebhookVerificationException(WebhookVerificationException.MissingSignature, "Finatic-Signature header is missing");
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(rawBody);
            }
            catch (JsonException)
            {
                throw new WebhookVerificationException(WebhookVerificationException.InvalidPayload, "webhook body is not valid JSON");
            }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new WebhookVerificationException(WebhookVerificationException.InvalidPayload, "webhook body must be a JSON object");
                DateTimeOffset? createdAt = root.TryGetProperty("createdAt", out var created) && created.ValueKind == JsonValueKind.String
                    ? ParseInstant(created.GetString()) : null;
                return Decode(root, createdAt, Encoding.UTF8.GetString(rawBody));
            }
        }

        private static List<byte[]>? ParseSignatures(string text, string prefix)
        {
            var result = new List<byte[]>();
            foreach (var part in text.Split(','))
            {
                var p = part.Trim();
                if (!p.StartsWith(prefix, StringComparison.Ordinal) || !HexSha256.IsMatch(p.Substring(prefix.Length))) return null;
                result.Add(Convert.FromHexString(p.Substring(prefix.Length)));
            }
            return result.Count == 0 ? null : result;
        }

        // Every secret is compared with every signature (no early exit), constant time each.
        private static bool AnyMatches(byte[] signed, List<byte[]> sigs, List<string> secrets)
        {
            var matched = false;
            foreach (var secret in secrets)
            {
                var want = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
                foreach (var got in sigs)
                    if (CryptographicOperations.FixedTimeEquals(got, want)) matched = true;
            }
            return matched;
        }

        private static WebhookEvent Decode(JsonElement root, DateTimeOffset? createdAt, string raw)
        {
            string Required(JsonElement obj, string name, string path)
            {
                if (!obj.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String)
                    throw new WebhookVerificationException(WebhookVerificationException.InvalidPayload,
                        $"signature is valid but the body does not match FDXWebhookPayload: missing {path}{name}");
                return v.GetString()!;
            }
            string? Optional(JsonElement obj, string name) =>
                obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            var eventId = Required(root, "eventId", "");
            var eventType = Required(root, "eventType", "");
            var companyAccountId = Required(root, "companyAccountId", "");
            var environment = Required(root, "environment", "");
            Required(root, "createdAt", "");
            if (createdAt == null)
                throw new WebhookVerificationException(WebhookVerificationException.InvalidPayload, "createdAt is not an ISO-8601 instant");
            if (!root.TryGetProperty("resource", out var resourceEl) || resourceEl.ValueKind != JsonValueKind.Object)
                throw new WebhookVerificationException(WebhookVerificationException.InvalidPayload,
                    "signature is valid but the body does not match FDXWebhookPayload: missing resource");
            var resource = new WebhookResource(Required(resourceEl, "resourceType", "resource."), Required(resourceEl, "resourceId", "resource."),
                Optional(resourceEl, "accountId"), Optional(resourceEl, "grantId"));
            var data = root.TryGetProperty("data", out var dataEl) ? dataEl.Clone() : default;
            if (data.ValueKind != JsonValueKind.Undefined && data.ValueKind != JsonValueKind.Null && data.ValueKind != JsonValueKind.Object)
                throw new WebhookVerificationException(WebhookVerificationException.InvalidPayload, "data must be an object");

            var extra = new Dictionary<string, JsonElement>();
            foreach (var p in root.EnumerateObject())
                if (!KnownFields.Contains(p.Name)) extra[p.Name] = p.Value.Clone();

            return new WebhookEvent
            {
                EventId = eventId,
                EventType = eventType,
                CreatedAt = createdAt.Value,
                CompanyAccountId = companyAccountId,
                Environment = environment,
                AccountId = Optional(root, "accountId"),
                GrantId = Optional(root, "grantId"),
                SchemaVersion = Optional(root, "schemaVersion"),
                Resource = resource,
                Data = data,
                AdditionalProperties = extra,
                Raw = raw,
            };
        }

        private static DateTimeOffset? ParseInstant(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            return DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value) ? value : null;
        }
    }
}
