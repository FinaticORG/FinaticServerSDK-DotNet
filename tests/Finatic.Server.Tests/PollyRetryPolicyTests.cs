using System.Net;
using Finatic.Server.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Finatic.Server.Tests;

/// <summary>
/// COV15-29: the generated Polly extension (templates/IHttpClientBuilderExtensions.mustache) retries a request only
/// when it is safe to send again: GET/HEAD/OPTIONS, or a write with an Idempotency-Key (retry.json).
/// </summary>
public class PollyRetryPolicyTests
{
    private sealed class AlwaysUnavailable : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    private static async Task<int> Send(HttpMethod method, string? idempotencyKey, int retries = 3)
    {
        var inner = new AlwaysUnavailable();
        var services = new ServiceCollection();
        services.AddHttpClient("t").ConfigurePrimaryHttpMessageHandler(() => inner).AddRetryPolicy(retries);
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("t");
        using var request = new HttpRequestMessage(method, "http://x/orders");
        if (idempotencyKey != null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (method != HttpMethod.Get && method != HttpMethod.Head) request.Content = new StringContent("{}");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        return inner.Calls;
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task WriteWithoutIdempotencyKeyIsSentOnce(string method) =>
        Assert.Equal(1, await Send(new HttpMethod(method), null));

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task WriteWithIdempotencyKeyIsRetried(string method) =>
        Assert.Equal(4, await Send(new HttpMethod(method), "k-1"));

    [Fact]
    public async Task BlankIdempotencyKeyDoesNotCount() =>
        Assert.Equal(1, await Send(HttpMethod.Post, "   "));

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public async Task ReadsAreRetried(string method) =>
        Assert.Equal(4, await Send(new HttpMethod(method), null));
}
