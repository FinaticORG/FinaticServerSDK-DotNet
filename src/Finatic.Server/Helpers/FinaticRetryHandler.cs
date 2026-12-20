// Hand-written (not generated).
#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Finatic.Server
{
    /// <summary>
    /// Adds <c>X-Finatic-SDK</c> to every request and retries idempotent requests
    /// (GET/HEAD/OPTIONS, or writes carrying an <c>Idempotency-Key</c>) on
    /// 429/502/503/504 and connection errors, with full-jitter exponential backoff
    /// (0.5 s base, 8 s cap). <c>Retry-After</c> is honored up to 60 s; a longer
    /// one returns the response as is. Writes without a key are never retried.
    /// </summary>
    public sealed class FinaticRetryHandler : DelegatingHandler
    {
        /// <summary>Default retries after the first attempt.</summary>
        public const int DefaultMaxRetries = 3;
        /// <summary>First backoff ceiling; doubles per attempt.</summary>
        public static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(500);
        /// <summary>Backoff ceiling cap.</summary>
        public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(8);
        /// <summary>Longest Retry-After the SDK waits for.</summary>
        public static readonly TimeSpan RetryAfterMax = TimeSpan.FromSeconds(60);

        private static readonly int[] RetryableStatuses = { 429, 502, 503, 504 };

        /// <summary>Retries after the first attempt (0 disables).</summary>
        public int MaxRetries { get; }

        internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;
        internal Func<double> Random { get; set; } = System.Random.Shared.NextDouble;
        internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

        /// <summary>Create the handler; set <see cref="DelegatingHandler.InnerHandler"/> when used outside IHttpClientFactory.</summary>
        public FinaticRetryHandler(int maxRetries = DefaultMaxRetries)
        {
            MaxRetries = Math.Max(0, maxRetries);
        }

        /// <summary>Whether the request may be sent again without risking a duplicate effect.</summary>
        public static bool IsRetryableRequest(HttpRequestMessage request)
        {
            var method = request.Method.Method.ToUpperInvariant();
            switch (method)
            {
                case "GET":
                case "HEAD":
                case "OPTIONS":
                    return true;
                case "POST":
                case "PUT":
                case "PATCH":
                case "DELETE":
                    return request.Headers.TryGetValues("Idempotency-Key", out var values)
                        && values.Any(v => !string.IsNullOrWhiteSpace(v));
                default:
                    return false;
            }
        }

        /// <summary>
        /// The wait a Retry-After header asks for: delta-seconds (digits, optional fraction) or an HTTP-date;
        /// null for anything else (signs, exponents, NaN, Infinity text). Values too large for a
        /// <see cref="TimeSpan"/> are capped at <see cref="TimeSpan.MaxValue"/>, which the retry limit then rejects.
        /// </summary>
        public static TimeSpan? ParseRetryAfter(string? value, DateTimeOffset now)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var text = value.Trim();
            if (DeltaSeconds.IsMatch(text))
            {
                var seconds = double.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                // Digits only, so never NaN; a value past TimeSpan's range (or past double's) is capped, not thrown.
                return double.IsInfinity(seconds) || seconds >= TimeSpan.MaxValue.TotalSeconds ? TimeSpan.MaxValue : TimeSpan.FromSeconds(seconds);
            }
            if (DateTimeOffset.TryParseExact(text, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                return when > now ? when - now : TimeSpan.Zero;
            return null;
        }

        private static readonly System.Text.RegularExpressions.Regex DeltaSeconds =
            new(@"^[0-9]+(\.[0-9]+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Full-jitter backoff for retry number <paramref name="attempt"/> (0-based).</summary>
        public static TimeSpan BackoffDelay(int attempt, Func<double> random)
        {
            var ceiling = attempt >= 5 ? MaxBackoff : TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, BaseDelay.Ticks << attempt));
            return TimeSpan.FromTicks((long)(random() * ceiling.Ticks));
        }

        private static TimeSpan? RetryAfter(HttpResponseMessage response, DateTimeOffset now)
        {
            RetryConditionHeaderValue? header = response.Headers.RetryAfter;
            if (header == null)
            {
                return response.Headers.TryGetValues("Retry-After", out var raw) ? ParseRetryAfter(raw.FirstOrDefault(), now) : null;
            }
            if (header.Delta is TimeSpan delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
            if (header.Date is DateTimeOffset date) return date > now ? date - now : TimeSpan.Zero;
            return null;
        }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Remove(SdkInfo.HeaderName);
            request.Headers.TryAddWithoutValidation(SdkInfo.HeaderName, SdkInfo.HeaderValue);
            if (request.Content != null)
            {
                // Buffer once so the body can be sent again on a retry.
                await request.Content.LoadIntoBufferAsync().ConfigureAwait(false);
            }
            var retryable = MaxRetries > 0 && IsRetryableRequest(request);

            for (var attempt = 0; ; attempt++)
            {
                HttpResponseMessage? response = null;
                Exception? failure = null;
                try
                {
                    response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException e)
                {
                    failure = e;
                }
                catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
                {
                    failure = e; // HttpClient timeout, not caller cancellation
                }

                TimeSpan? delay = null;
                if (retryable && attempt < MaxRetries && !cancellationToken.IsCancellationRequested)
                {
                    if (response != null && RetryableStatuses.Contains((int)response.StatusCode))
                    {
                        var wait = RetryAfter(response, Now());
                        if (wait == null) delay = BackoffDelay(attempt, Random);
                        else if (wait <= RetryAfterMax) delay = wait;
                    }
                    else if (failure != null)
                    {
                        delay = BackoffDelay(attempt, Random);
                    }
                }

                if (delay == null)
                {
                    if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                    return response!;
                }
                response?.Dispose();
                await Delay(delay.Value, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
