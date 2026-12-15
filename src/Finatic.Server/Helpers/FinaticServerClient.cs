// Hand-written (not generated).
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Finatic.Server.Api;
using Finatic.Server.Client;
using Finatic.Server.Extensions;
using Finatic.Server.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Finatic.Server
{
    /// <summary>Options for <see cref="FinaticServerClient"/>.</summary>
    public sealed class FinaticClientOptions
    {
        /// <summary>API host. Default https://api.finatic.dev.</summary>
        public string BaseUrl { get; set; } = FinaticServerClient.DefaultBaseUrl;

        /// <summary>
        /// Sent as <c>X-Finatic-Environment</c> on every request. Sandbox is Finatic
        /// synthetic data (<c>fntc_sandbox_</c> keys); broker paper/sim accounts stay Live.
        /// When null the client infers it: the <c>FINATIC_API_ENVIRONMENT</c> variable
        /// (<c>live</c> or <c>sandbox</c>), then the key prefix (<c>fntc_sandbox_</c> is
        /// sandbox), otherwise live. An explicit value always wins.
        /// </summary>
        public FinaticEnvironment? Environment { get; set; }

        /// <summary>Retries after the first attempt (default 3, or FINATIC_MAX_RETRIES; 0 disables).</summary>
        public int? MaxRetries { get; set; }

        /// <summary>Request timeout (HttpClient default when null).</summary>
        public TimeSpan? Timeout { get; set; }

        /// <summary>Primary HTTP handler (proxies, tests). The SDK retry handler wraps it.</summary>
        public HttpMessageHandler? PrimaryHandler { get; set; }
    }

    /// <summary>An API error envelope or non-success HTTP status.</summary>
    public sealed class FinaticApiException : Exception
    {
        /// <summary>HTTP status.</summary>
        public HttpStatusCode StatusCode { get; }
        /// <summary>Finatic error code, when present.</summary>
        public string? Code { get; }
        /// <summary>Request trace id, when present.</summary>
        public string? TraceId { get; }
        /// <summary>Raw response body.</summary>
        public string RawContent { get; }

        internal FinaticApiException(string what, HttpStatusCode status, string? code, string? message, string? traceId, string raw)
            : base($"finatic: {what}: {(code != null ? code + ": " : "")}{message ?? "request failed"} (HTTP {(int)status})")
        {
            StatusCode = status;
            Code = code;
            TraceId = traceId;
            RawContent = raw;
        }

        internal static FinaticApiException From(string what, IApiResponse response)
        {
            string? code = null, message = null, trace = null;
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(response.RawContent) ? "{}" : response.RawContent);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                    {
                        code = Str(error, "code");
                        message = Str(error, "message");
                    }
                    else if (root.TryGetProperty("detail", out var detail))
                    {
                        message = detail.ValueKind == JsonValueKind.String ? detail.GetString() : detail.GetRawText();
                    }
                    trace = Str(root, "trace_id");
                }
            }
            catch (JsonException)
            {
                message = response.RawContent;
            }
            return new FinaticApiException(what, response.StatusCode, code, message, trace, response.RawContent ?? "");
        }

        internal static FinaticApiException FromEnvelope(string what, HttpStatusCode status, Dictionary<string, object>? error, string? traceId, string raw)
        {
            return new FinaticApiException(what, status, ToText(error, "code"), ToText(error, "message"), traceId, raw);
        }

        private static string? Str(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static string? ToText(Dictionary<string, object>? map, string key)
        {
            if (map == null || !map.TryGetValue(key, out var value) || value == null) return null;
            return value is JsonElement e ? (e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText()) : value.ToString();
        }
    }

    /// <summary>Result of <see cref="FinaticServerClient.StartSessionAsync"/>.</summary>
    public sealed class FinaticSession
    {
        /// <summary>Session id.</summary>
        public string SessionId { get; init; } = "";
        /// <summary>Company id.</summary>
        public string CompanyId { get; init; } = "";
        /// <summary>Server-authoritative user id; set only when <see cref="Authenticated"/>.</summary>
        public string? UserId { get; init; }
        /// <summary>Session status.</summary>
        public SessionStatus Status { get; init; }
        /// <summary>True for an active session carrying the user id. Account reads require it.</summary>
        public bool Authenticated { get; init; }
        /// <summary>A user id was supplied but not applied.</summary>
        public bool ProvidedUserIdRejected { get; init; }
        /// <summary>Portal connection management still needs link-user / OTP step-up.</summary>
        public bool PortalConnectionManagementPending { get; init; }
        /// <summary>The generated response data.</summary>
        public SessionResponseData Raw { get; init; } = null!;
    }

    /// <summary>Connect portal URL options.</summary>
    public sealed class PortalOptions
    {
        /// <summary>Preset theme name.</summary>
        public string? Theme { get; set; }
        /// <summary>Custom theme, sent as base64 JSON (theme=custom&amp;themeObject=...).</summary>
        public IDictionary<string, object>? CustomTheme { get; set; }
        /// <summary>Limit the list to these broker ids.</summary>
        public IList<string>? Brokers { get; set; }
        /// <summary>"broker" or "exchange".</summary>
        public string? Kind { get; set; }
        /// <summary>Asset classes (AND).</summary>
        public IList<string>? AssetClasses { get; set; }
        /// <summary>Functional capabilities (AND).</summary>
        public IList<string>? Capabilities { get; set; }
        /// <summary>Any of "production", "beta", "alpha".</summary>
        public IList<string>? Stage { get; set; }
        /// <summary>Prefill the sign-in email.</summary>
        public string? Email { get; set; }
        /// <summary>"light" or "dark".</summary>
        public string? Mode { get; set; }
    }

    internal sealed class FinaticTokenProvider : TokenProvider<ApiKeyToken>
    {
        private readonly string _apiKey;
        private volatile string? _sessionId;

        public FinaticTokenProvider(string apiKey)
            : base(new[] { new ApiKeyToken("-", ClientUtils.ApiKeyHeader.X_api_key, "") })
        {
            _apiKey = apiKey;
        }

        public string? SessionId { get => _sessionId; set => _sessionId = value; }

        internal override ValueTask<ApiKeyToken> GetAsync(string header = "", CancellationToken cancellation = default)
        {
            // Finatic auth headers carry the raw value (no "Bearer " prefix).
            return header switch
            {
                "x-api-key" => new(new ApiKeyToken(_apiKey, ClientUtils.ApiKeyHeader.X_api_key, "")),
                "x-session-id" => new(new ApiKeyToken(
                    _sessionId ?? throw new InvalidOperationException("Finatic session not started; call StartSessionAsync or SetSession first."),
                    ClientUtils.ApiKeyHeader.X_session_id, "")),
                _ => throw new ArgumentOutOfRangeException(nameof(header), header, "unknown Finatic auth header"),
            };
        }
    }

    /// <summary>
    /// The spec lists the session bearer as an alternative to <c>x-session-id</c>; the generator
    /// applies both. This SDK authenticates with <c>x-session-id</c> only, so the bearer scheme
    /// is satisfied by a token that adds no header.
    /// </summary>
    internal sealed class NoBearerToken : BearerToken
    {
        public NoBearerToken() : base("-") { }
        public override void UseInHeader(HttpRequestMessage request, string headerName) { }
    }

    internal sealed class NoBearerTokenProvider : TokenProvider<BearerToken>
    {
        public NoBearerTokenProvider() : base(new BearerToken[] { new NoBearerToken() }) { }
        internal override ValueTask<BearerToken> GetAsync(string header = "", CancellationToken cancellation = default) =>
            new(new NoBearerToken());
    }

    /// <summary>
    /// Server client. Keep it on your backend: it holds the company API key.
    /// Generated operations are on <see cref="Accounts"/>, <see cref="Session"/>, etc.
    /// and authenticate with the current session automatically. One client holds one
    /// session at a time; use one client per end-user session.
    /// </summary>
    public sealed partial class FinaticServerClient : IDisposable
    {
        /// <summary>Finatic production API.</summary>
        public const string DefaultBaseUrl = "https://api.finatic.dev";

        private readonly ServiceProvider _services;
        private readonly FinaticTokenProvider _tokens;
        private string? _companyId;
        private string? _userId;

        /// <summary>Account data and orders.</summary>
        public IAccountsApi Accounts { get; }
        /// <summary>Account grants.</summary>
        public IAccountGrantsApi AccountGrants { get; }
        /// <summary>Session bootstrap (init/start/portal).</summary>
        public ISessionApi Session { get; }
        /// <summary>Company session routes (API key).</summary>
        public ISessionsApi Sessions { get; }
        /// <summary>Public integration catalog.</summary>
        public IIntegrationsApi Integrations { get; }
        /// <summary>User offboarding.</summary>
        public IUserLifecycleApi UserLifecycle { get; }
        /// <summary>Webhook catalog and subscriptions.</summary>
        public IWebhooksApi Webhooks { get; }

        /// <summary>Retries configured for this client.</summary>
        public int MaxRetries { get; }

        /// <summary>Create a client for the company API key.</summary>
        public FinaticServerClient(string apiKey, FinaticClientOptions? options = null)
        {
            if (string.IsNullOrEmpty(apiKey)) throw new ArgumentException("API key is required", nameof(apiKey));
            options ??= new FinaticClientOptions();
            MaxRetries = options.MaxRetries ?? EnvRetries() ?? FinaticRetryHandler.DefaultMaxRetries;
            _tokens = new FinaticTokenProvider(apiKey);
            var baseUri = new Uri(options.BaseUrl.TrimEnd('/') + "/");
            var environment = FinaticEnvironmentValueConverter.ToJsonValue(ResolveEnvironment(apiKey, options.Environment));
            var retries = MaxRetries;

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<TokenProvider<ApiKeyToken>>(_tokens);
            services.AddSingleton<TokenProvider<BearerToken>>(new NoBearerTokenProvider());
            services.AddApi(config => config.ConfigureJsonOptions(FinaticJson.Install).AddApiHttpClients(
                client =>
                {
                    client.BaseAddress = baseUri;
                    client.DefaultRequestHeaders.UserAgent.ParseAdd(SdkInfo.Name + "/" + SdkInfo.Version);
                    if (environment != null) client.DefaultRequestHeaders.Add("X-Finatic-Environment", environment);
                    if (options.Timeout is TimeSpan timeout) client.Timeout = timeout;
                },
                builder =>
                {
                    builder.AddHttpMessageHandler(() => new FinaticRetryHandler(retries));
                    if (options.PrimaryHandler != null)
                    {
                        var primary = options.PrimaryHandler;
                        builder.ConfigurePrimaryHttpMessageHandler(() => new NonDisposingHandler(primary));
                    }
                }));
            _services = services.BuildServiceProvider();
            Accounts = _services.GetRequiredService<IAccountsApi>();
            AccountGrants = _services.GetRequiredService<IAccountGrantsApi>();
            Session = _services.GetRequiredService<ISessionApi>();
            Sessions = _services.GetRequiredService<ISessionsApi>();
            Integrations = _services.GetRequiredService<IIntegrationsApi>();
            UserLifecycle = _services.GetRequiredService<IUserLifecycleApi>();
            Webhooks = _services.GetRequiredService<IWebhooksApi>();
        }

        /// <summary>Explicit choice, then FINATIC_API_ENVIRONMENT, then the key prefix, else live.</summary>
        public static FinaticEnvironment ResolveEnvironment(string? apiKey, FinaticEnvironment? explicitEnvironment)
        {
            if (explicitEnvironment is FinaticEnvironment chosen) return chosen;
            switch (Environment.GetEnvironmentVariable("FINATIC_API_ENVIRONMENT"))
            {
                case "sandbox": return FinaticEnvironment.Sandbox;
                case "live": return FinaticEnvironment.Live;
            }
            return apiKey != null && apiKey.StartsWith("fntc_sandbox_", StringComparison.Ordinal)
                ? FinaticEnvironment.Sandbox
                : FinaticEnvironment.Live;
        }

        private static int? EnvRetries() =>
            int.TryParse(Environment.GetEnvironmentVariable("FINATIC_MAX_RETRIES"), out var n) ? n : null;

        /// <summary>Current session id, or null before <see cref="StartSessionAsync"/>.</summary>
        public string? SessionId => _tokens.SessionId;

        /// <summary>Company id of the current session.</summary>
        public string? CompanyId => _companyId;

        /// <summary>Authenticated user id of the current session.</summary>
        public string? UserId => _userId;

        /// <summary>Reuse a session started elsewhere.</summary>
        public void SetSession(string sessionId) => _tokens.SessionId = sessionId;

        /// <summary>
        /// Mint a one-time token (90-second TTL) with the company API key. Hand it to a
        /// Client SDK (browser or mobile); never send the API key to a device.
        /// </summary>
        public async Task<string> GetTokenAsync(CancellationToken cancellationToken = default)
        {
            var response = await Session.InitSessionAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            var envelope = Ensure("init session", response, response.Ok);
            if (envelope.Error != null)
                throw FinaticApiException.FromEnvelope("init session", response.StatusCode, envelope.Error, envelope.TraceId, response.RawContent);
            var token = envelope.Success?.Data?.OneTimeToken;
            if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("finatic: init session returned no one_time_token");
            return token;
        }

        /// <summary>
        /// Mint a one-time token and start a session with it. Pass the portal user id
        /// (from Connect onSuccess or an account.grant.created webhook) for an
        /// authenticated session; pass null for a portal-only session, then call
        /// <see cref="GetPortalUrlAsync"/>.
        /// </summary>
        public async Task<FinaticSession> StartSessionAsync(string? userId = null, CancellationToken cancellationToken = default)
        {
            var token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);
            var body = string.IsNullOrEmpty(userId)
                ? default
                : new Option<SessionStartRequest?>(new SessionStartRequest(new Option<string?>(userId)));
            var response = await Session.StartSessionAsync(token, sessionStartRequest: body, cancellationToken: cancellationToken).ConfigureAwait(false);
            var envelope = Ensure("start session", response, response.Ok);
            if (envelope.Error != null)
                throw FinaticApiException.FromEnvelope("start session", response.StatusCode, envelope.Error, envelope.TraceId, response.RawContent);
            var data = envelope.Success?.Data;
            if (data == null || string.IsNullOrEmpty(data.SessionId))
                throw new InvalidOperationException("finatic: start session returned no session_id");
            var authenticated = data.Status == SessionStatus.Active && !string.IsNullOrEmpty(data.UserId);
            var session = new FinaticSession
            {
                SessionId = data.SessionId,
                CompanyId = data.CompanyId,
                Status = data.Status,
                UserId = authenticated ? data.UserId : null,
                Authenticated = authenticated,
                ProvidedUserIdRejected = data.ProvidedUserIdRejected ?? false,
                PortalConnectionManagementPending = data.PortalConnectionManagementPending ?? false,
                Raw = data,
            };
            _tokens.SessionId = session.SessionId;
            _companyId = session.CompanyId;
            _userId = session.UserId;
            return session;
        }

        /// <summary>
        /// The hosted Connect URL for the current session. Redirect the user to it;
        /// treat the full URL as a secret.
        /// </summary>
        public async Task<string> GetPortalUrlAsync(PortalOptions? options = null, CancellationToken cancellationToken = default)
        {
            var sessionId = _tokens.SessionId ?? throw new InvalidOperationException("finatic: session not started; call StartSessionAsync first");
            var response = await Session.GetPortalUrlAsync(sessionId, cancellationToken: cancellationToken).ConfigureAwait(false);
            var envelope = Ensure("get portal url", response, response.Ok);
            if (envelope.Error != null)
                throw FinaticApiException.FromEnvelope("get portal url", response.StatusCode, envelope.Error, envelope.TraceId, response.RawContent);
            return BuildPortalUrl(envelope.Success?.Data?.PortalUrl ?? "", options ?? new PortalOptions());
        }

        /// <summary>Apply <see cref="PortalOptions"/> to a portal URL returned by the API.</summary>
        public static string BuildPortalUrl(string portalUrl, PortalOptions options)
        {
            if (!Uri.TryCreate(portalUrl, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
                throw new InvalidOperationException($"finatic: invalid portal URL received from API: \"{portalUrl}\"");
            var query = ParseQuery(uri.Query);
            if (options.CustomTheme != null)
            {
                query["theme"] = "custom";
                query["themeObject"] = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(options.CustomTheme));
            }
            else if (!string.IsNullOrEmpty(options.Theme))
            {
                query["theme"] = options.Theme!;
            }
            if (options.Brokers is { Count: > 0 })
                query["brokers"] = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(options.Brokers));
            if (!string.IsNullOrEmpty(options.Kind)) query["type"] = options.Kind!;
            var classes = Dedupe(options.AssetClasses);
            if (classes.Count > 0) query["asset_classes"] = string.Join(",", classes);
            var caps = Dedupe(options.Capabilities);
            if (caps.Count > 0) query["functional_capabilities"] = string.Join(",", caps);
            if (options.Stage is { Count: > 0 }) query["stage"] = string.Join(",", options.Stage);
            if (!string.IsNullOrEmpty(options.Email)) query["email"] = options.Email!;
            if (!string.IsNullOrEmpty(options.Mode)) query["mode"] = options.Mode!;
            var builder = new UriBuilder(uri)
            {
                Query = string.Join("&", query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))),
            };
            return builder.Uri.AbsoluteUri;
        }

        private static List<KeyValuePair<string, string>> ParseQueryPairs(string query) =>
            query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .Select(p => new KeyValuePair<string, string>(Uri.UnescapeDataString(p[0]), p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : ""))
                .ToList();

        private static SortedDictionary<string, string> ParseQuery(string query)
        {
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in ParseQueryPairs(query)) result[kv.Key] = kv.Value;
            return result;
        }

        private static List<string> Dedupe(IList<string>? values)
        {
            var output = new List<string>();
            if (values == null) return output;
            foreach (var raw in values)
            {
                var v = raw?.Trim();
                if (!string.IsNullOrEmpty(v) && !output.Contains(v)) output.Add(v);
            }
            return output;
        }

        internal static TEnv Ensure<TEnv>(string what, IApiResponse response, Func<TEnv?> ok) where TEnv : class
        {
            if (!response.IsSuccessStatusCode) throw FinaticApiException.From(what, response);
            TEnv? envelope;
            try
            {
                envelope = ok();
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
            {
                throw new FinaticApiException(what, response.StatusCode, "invalid_response", e.Message, null, response.RawContent);
            }
            return envelope ?? throw new FinaticApiException(what, response.StatusCode, "invalid_response", "empty response", null, response.RawContent);
        }

        /// <summary>Dispose the underlying HTTP clients.</summary>
        public void Dispose() => _services.Dispose();

        private sealed class NonDisposingHandler : DelegatingHandler
        {
            public NonDisposingHandler(HttpMessageHandler inner) : base(inner) { }
            protected override void Dispose(bool disposing) { /* the caller owns the primary handler */ }
        }
    }
}
