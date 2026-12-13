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
using Finatic.Server.Client;
using Finatic.Server.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Finatic.Server
{
    /// <summary>A webhook delivery failed verification; <see cref="Reason"/> is a stable code.</summary>
    public sealed class WebhookVerificationException : Exception
    {
        /// <summary>Signature header missing.</summary>
        public const string MissingSignature = "missing_signature";
        /// <summary>Signature header is not sha256=&lt;64 hex&gt;.</summary>
        public const string InvalidSignatureFormat = "invalid_signature_format";
        /// <summary>HMAC does not match.</summary>
        public const string SignatureMismatch = "signature_mismatch";
        /// <summary>Signed body is not a valid webhook payload.</summary>
        public const string InvalidPayload = "invalid_payload";
        /// <summary>Signed body has no valid createdAt.</summary>
        public const string MissingTimestamp = "missing_timestamp";
        /// <summary>createdAt is outside the replay window.</summary>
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
        /// <summary>Signed creation time.</summary>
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
        /// <summary>Decoded data of grouped-sync events (account.orders.updated / account.transactions.updated), else null.</summary>
        public FDXSyncSummaryData? SyncSummary { get; init; }
        /// <summary>Top-level fields this SDK does not model (kept for forward compatibility).</summary>
        public IReadOnlyDictionary<string, JsonElement> AdditionalProperties { get; init; } = new Dictionary<string, JsonElement>();
        /// <summary>The exact body that was verified.</summary>
        public string Raw { get; init; } = "";
        /// <summary>Whether <see cref="EventType"/> is in this SDK's contract.</summary>
        public bool IsKnownEventType => FinaticWebhooks.KnownEventTypes.Contains(EventType);
    }

    /// <summary>
    /// Verify Finatic webhook deliveries. Finatic signs each delivery with HMAC-SHA256
    /// over the exact raw body, keyed with the endpoint signing secret (its UTF-8 bytes,
    /// as given), and sends <c>Finatic-Signature: sha256=&lt;hex&gt;</c> (mirrored as
    /// <c>X-Finatic-Signature</c>). The timestamp header is not signed, so the replay
    /// window is measured from the signed body's <c>createdAt</c>. Delivery is
    /// at-least-once: deduplicate on <c>eventId</c>.
    /// </summary>
    public static partial class FinaticWebhooks
    {
        /// <summary>Default replay window in seconds (same as the Python and Node SDKs).</summary>
        public const double DefaultToleranceSeconds = 300;

        /// <summary>Signature headers, checked in order (case-insensitive).</summary>
        public static readonly IReadOnlyList<string> SignatureHeaders = new[] { "Finatic-Signature", "X-Finatic-Signature" };

        /// <summary>Grouped-sync event types and their resource type.</summary>
        public static readonly IReadOnlyDictionary<string, string> GroupedSyncEventResources = new Dictionary<string, string>
        {
            ["account.orders.updated"] = "orders",
            ["account.transactions.updated"] = "transactions",
        };

        private static readonly Regex HexSha256 = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);
        private static readonly string[] KnownFields =
            { "eventId", "eventType", "createdAt", "companyAccountId", "environment", "accountId", "grantId", "schemaVersion", "resource", "data" };

        private static readonly Lazy<JsonSerializerOptions> ModelJson = new(() =>
        {
            var services = new ServiceCollection();
            new HostConfiguration(services).ConfigureJsonOptions(FinaticJson.Install);
            using var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<JsonSerializerOptionsProvider>().Options;
        });

        /// <summary>
        /// Whether <paramref name="signatureHeader"/> (sha256=&lt;hex&gt;) matches
        /// HMAC-SHA256(secret, rawBody), in constant time. Does not check the replay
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
            Verify(Encoding.UTF8.GetBytes(rawBody), headers.Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key, new[] { h.Value })), secret, toleranceSeconds, now);

        /// <summary>Verify a delivery given raw body bytes and simple headers.</summary>
        public static WebhookEvent Verify(byte[] rawBody, IEnumerable<KeyValuePair<string, string>> headers, string secret,
            double? toleranceSeconds = DefaultToleranceSeconds, DateTimeOffset? now = null) =>
            Verify(rawBody, headers.Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key, new[] { h.Value })), secret, toleranceSeconds, now);

        /// <summary>
        /// Verify a Finatic webhook delivery and return the decoded event.
        /// <paramref name="rawBody"/> must be the request body exactly as received.
        /// Headers are matched case-insensitively (works with HttpRequestHeaders and
        /// ASP.NET Core's IHeaderDictionary via a Select). <paramref name="toleranceSeconds"/>
        /// bounds |now - createdAt| and defaults to 300; <c>null</c> or <c>0</c> skips the
        /// window (manual redeliveries; dedupe on eventId either way).
        /// </summary>
        /// <exception cref="WebhookVerificationException">Verification failed; see Reason.</exception>
        public static WebhookEvent Verify(byte[] rawBody, IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers, string secret,
            double? toleranceSeconds = DefaultToleranceSeconds, DateTimeOffset? now = null)
        {
            if (rawBody == null) throw new ArgumentNullException(nameof(rawBody));
            if (string.IsNullOrEmpty(secret)) throw new ArgumentException("the endpoint signing secret is required", nameof(secret));

            string? signature = null;
            var headerList = headers?.ToList() ?? new List<KeyValuePair<string, IEnumerable<string>>>();
            foreach (var name in SignatureHeaders)
            {
                var value = headerList.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(h => h.Value ?? Array.Empty<string>())
                    .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                if (value != null) { signature = value.Trim(); break; }
            }
            if (signature == null)
                throw new WebhookVerificationException(WebhookVerificationException.MissingSignature, "Finatic-Signature header is missing");
            if (!signature.StartsWith("sha256=", StringComparison.Ordinal) || !HexSha256.IsMatch(signature.Substring(7)))
                throw new WebhookVerificationException(WebhookVerificationException.InvalidSignatureFormat, "Finatic-Signature must be sha256=<hex>");
            if (!VerifySignature(rawBody, signature, secret))
                throw new WebhookVerificationException(WebhookVerificationException.SignatureMismatch, "webhook signature does not match");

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

                var window = toleranceSeconds ?? 0;
                DateTimeOffset? createdAt = root.TryGetProperty("createdAt", out var created) && created.ValueKind == JsonValueKind.String
                    ? ParseInstant(created.GetString()) : null;
                if (window > 0)
                {
                    if (createdAt == null)
                        throw new WebhookVerificationException(WebhookVerificationException.MissingTimestamp, "webhook body has no valid createdAt");
                    var skew = Math.Abs(((now ?? DateTimeOffset.UtcNow) - createdAt.Value).TotalSeconds);
                    if (skew > window)
                        throw new WebhookVerificationException(WebhookVerificationException.TimestampOutsideTolerance,
                            string.Format(CultureInfo.InvariantCulture, "webhook createdAt is {0:0}s from now (tolerance {1:0}s)", skew, window));
                }
                return Decode(root, createdAt, Encoding.UTF8.GetString(rawBody));
            }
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

            FDXSyncSummaryData? summary = null;
            if (GroupedSyncEventResources.ContainsKey(eventType))
            {
                try
                {
                    summary = DecodeGroupedSync(eventType, resource, data);
                }
                catch (FormatException e)
                {
                    throw new WebhookVerificationException(WebhookVerificationException.InvalidPayload, "invalid grouped-sync event: " + e.Message);
                }
            }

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
                SyncSummary = summary,
                AdditionalProperties = extra,
                Raw = raw,
            };
        }

        /// <summary>
        /// Typed sync summary of a grouped-sync event. Checks the event type, resource
        /// scope and count variant but does not authenticate; call Verify first.
        /// </summary>
        /// <exception cref="FormatException">Not a grouped-sync event, or malformed.</exception>
        public static FDXSyncSummaryData DecodeGroupedSync(string eventType, WebhookResource resource, JsonElement data)
        {
            if (!GroupedSyncEventResources.TryGetValue(eventType, out var expected))
                throw new FormatException($"\"{eventType}\" is not a grouped-sync event");
            if (resource.ResourceType != expected)
                throw new FormatException("grouped event resourceType does not match eventType");
            if (string.IsNullOrEmpty(resource.AccountId) || string.IsNullOrEmpty(resource.GrantId))
                throw new FormatException("grouped event resource requires accountId and grantId");
            if (data.ValueKind != JsonValueKind.Object)
                throw new FormatException("grouped-sync event has no data object");
            FDXSyncSummaryData? summary;
            try
            {
                summary = data.Deserialize<FDXSyncSummaryData>(ModelJson.Value);
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
            {
                throw new FormatException("invalid grouped-sync data: " + e.Message, e);
            }
            if (summary == null) throw new FormatException("grouped-sync event has no data");
            var hasFills = data.TryGetProperty("changeCounts", out var counts) && counts.ValueKind == JsonValueKind.Object
                && counts.TryGetProperty("fillsCreated", out _);
            if (eventType == "account.orders.updated" && !hasFills)
                throw new FormatException("account.orders.updated requires changeCounts.fillsCreated");
            if (eventType == "account.transactions.updated" && hasFills)
                throw new FormatException("account.transactions.updated must not include changeCounts.fillsCreated");
            return summary;
        }

        private static DateTimeOffset? ParseInstant(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            return DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value) ? value : null;
        }
    }
}
