// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using Finatic.Server.Client;

namespace Finatic.Server
{
    /// <summary>
    /// An API error envelope (<c>{"error": {...}, "trace_id": ...}</c>) or any other failed
    /// request (non-JSON body, non-success status). One type for every failure.
    /// </summary>
    public sealed class FinaticApiException : Exception
    {
        /// <summary>HTTP status.</summary>
        public HttpStatusCode StatusCode { get; }
        /// <summary>Finatic error code, when present.</summary>
        public string? Code { get; }
        /// <summary>The API's error message, without the SDK prefix.</summary>
        public string? ApiMessage { get; }
        /// <summary>The offending request field, when the API names one; otherwise null.</summary>
        public string? Field { get; }
        /// <summary>Request trace id, when present.</summary>
        public string? TraceId { get; }
        /// <summary>The raw <c>error.details</c> map, when present.</summary>
        public IReadOnlyDictionary<string, JsonElement>? Details { get; }
        /// <summary>The <c>Retry-After</c> the server sent, when present.</summary>
        public TimeSpan? RetryAfter { get; }
        /// <summary>Raw response body.</summary>
        public string RawContent { get; }

        internal FinaticApiException(string what, HttpStatusCode status, string? code, string? message, string? traceId, string raw,
            string? field = null, IReadOnlyDictionary<string, JsonElement>? details = null, TimeSpan? retryAfter = null)
            : base($"finatic: {what}: {(code != null ? code + ": " : "")}{message ?? "request failed"} (HTTP {(int)status})")
        {
            StatusCode = status;
            Code = code;
            ApiMessage = message;
            Field = string.IsNullOrEmpty(field) ? null : field;
            TraceId = traceId;
            Details = details;
            RetryAfter = retryAfter;
            RawContent = raw;
        }

        internal static FinaticApiException From(string what, IApiResponse response)
        {
            TimeSpan? retryAfter = null;
            try
            {
                var raw = response.Headers.RetryAfter;
                if (raw?.Delta is TimeSpan delta) retryAfter = delta;
                else if (raw?.Date is DateTimeOffset date) retryAfter = date > DateTimeOffset.UtcNow ? date - DateTimeOffset.UtcNow : TimeSpan.Zero;
            }
            catch (Exception) { /* headers are optional */ }
            return Parse(what, response.StatusCode, response.RawContent, retryAfter);
        }

        internal static FinaticApiException FromEnvelope(string what, HttpStatusCode status, Dictionary<string, object>? error, string? traceId, string raw)
        {
            var parsed = Parse(what, status, raw, null);
            if (parsed.Code != null || parsed.ApiMessage != null) return parsed;
            return new FinaticApiException(what, status, ToText(error, "code"), ToText(error, "message"), traceId ?? parsed.TraceId, raw);
        }

        /// <summary>Parse an error body: the envelope, FastAPI-style <c>detail</c>, or plain text.</summary>
        internal static FinaticApiException Parse(string what, HttpStatusCode status, string? raw, TimeSpan? retryAfter)
        {
            raw ??= "";
            string? code = null, message = null, trace = null, field = null;
            Dictionary<string, JsonElement>? details = null;
            try
            {
                using var doc = JsonDocument.Parse(raw.Length == 0 ? "{}" : raw);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    trace = Str(root, "trace_id");
                    if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                    {
                        code = Str(error, "code");
                        message = Str(error, "message");
                        field = Str(error, "field");
                        if (error.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object)
                        {
                            details = d.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
                            field ??= Str(d, "field");
                        }
                        if (field == null && error.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var f in fields.EnumerateArray())
                            {
                                if (f.ValueKind == JsonValueKind.Object && Str(f, "path") is { Length: > 0 } path) { field = path; break; }
                            }
                        }
                        if (field == null && details != null && details.TryGetValue("errors", out var errs) && errs.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in errs.EnumerateArray())
                            {
                                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("loc", out var eloc) && eloc.ValueKind == JsonValueKind.Array)
                                {
                                    var joined = string.Join(".", eloc.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText()));
                                    if (joined.Length > 0) field = joined;
                                    break;
                                }
                            }
                        }
                    }
                    else if (root.TryGetProperty("detail", out var detail))
                    {
                        if (detail.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in detail.EnumerateArray())
                            {
                                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("loc", out var loc) && loc.ValueKind == JsonValueKind.Array)
                                {
                                    field = string.Join(".", loc.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText()));
                                    message ??= Str(item, "msg");
                                    break;
                                }
                            }
                        }
                        message ??= detail.ValueKind == JsonValueKind.String ? detail.GetString() : detail.GetRawText();
                    }
                }
                else
                {
                    message = raw;
                }
            }
            catch (JsonException)
            {
                message = raw;
            }
            return new FinaticApiException(what, status, code, message, trace, raw, field, details, retryAfter);
        }

        private static string? Str(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static string? ToText(Dictionary<string, object>? map, string key)
        {
            if (map == null || !map.TryGetValue(key, out var value) || value == null) return null;
            return value is JsonElement e ? (e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText()) : value.ToString();
        }
    }
}
