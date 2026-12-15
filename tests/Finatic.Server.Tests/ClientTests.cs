using System.Reflection;
using System.Text;
using Finatic.Server.Model;
using Xunit;

namespace Finatic.Server.Tests;

public class ClientTests
{
    internal static readonly Guid Account = Guid.Parse("8b1f6a3e-2c4d-4e5f-9a0b-1c2d3e4f5a6b");

    internal static Dictionary<string, FakeHttp.Route> SessionRoutes(string? userId) => new()
    {
        ["POST /api/v1/session/init"] = (r, _) => new[] { "key_123", "fntc_sandbox_abc", "fntc_live_abc" }.Contains(FakeHttp.Header(r, "x-api-key"))
            ? (200, FakeHttp.Envelope(new { one_time_token = "ott_1", expires_at = "2026-12-12T12:00:00Z" }))
            : (401, """{"error":{"message":"bad key","code":"unauthorized"},"trace_id":"t"}"""),
        ["POST /api/v1/session/start"] = (r, _) =>
        {
            if (FakeHttp.Header(r, "One-Time-Token") != "ott_1") return (401, """{"error":{"message":"bad token"}}""");
            var data = new Dictionary<string, object?> { ["session_id"] = "sess_1", ["company_id"] = "co_1", ["status"] = "active", ["expires_at"] = "2026-12-12T13:00:00Z" };
            if (userId != null) data["user_id"] = userId;
            return (200, FakeHttp.Envelope(data));
        },
        ["GET /api/v1/session/portal"] = (r, _) => FakeHttp.Header(r, "x-session-id") == "sess_1"
            ? (200, FakeHttp.Envelope(new { portal_url = "https://connect.finatic.dev/portal/tok?x=1" }))
            : (401, """{"error":{"message":"no session"}}"""),
    };

    internal static FinaticServerClient Client(FakeHttp http, string key = "key_123", FinaticEnvironment? env = null) =>
        new(key, new FinaticClientOptions { BaseUrl = "https://api.test", PrimaryHandler = http, MaxRetries = 0, Environment = env });

    [Fact]
    public async Task EnvironmentIsInferredFromTheKeyPrefix()
    {
        Environment.SetEnvironmentVariable("FINATIC_API_ENVIRONMENT", null);
        foreach (var (key, env, expected) in new (string, FinaticEnvironment?, string)[]
        {
            ("fntc_sandbox_abc", null, "sandbox"),
            ("fntc_live_abc", null, "live"),
            ("key_123", null, "live"),
            ("fntc_sandbox_abc", FinaticEnvironment.Live, "live"),
        })
        {
            var http = new FakeHttp(SessionRoutes("user_1"));
            using var client = Client(http, key, env);
            await client.StartSessionAsync("user_1");
            Assert.NotEmpty(http.Seen);
            Assert.Equal(expected, client.Environment.ToString().ToLowerInvariant());
            foreach (var (req, _) in http.Seen)
                Assert.Equal(expected, FakeHttp.Header(req, "X-Finatic-Environment"));
        }
    }

    [Fact]
    public async Task StartSessionAndHeaders()
    {
        var http = new FakeHttp(SessionRoutes("user_1"));
        using var client = Client(http, env: FinaticEnvironment.Sandbox);
        var s = await client.StartSessionAsync("user_1");
        Assert.Equal("sess_1", s.SessionId);
        Assert.True(s.Authenticated);
        Assert.Equal("user_1", s.UserId);
        Assert.Equal("sess_1", client.SessionId);
        foreach (var (req, _) in http.Seen)
        {
            Assert.Equal(SdkInfo.HeaderValue, FakeHttp.Header(req, SdkInfo.HeaderName));
            Assert.Equal("sandbox", FakeHttp.Header(req, "X-Finatic-Environment"));
            Assert.Contains("Finatic.Server/", FakeHttp.Header(req, "User-Agent"));
        }
        Assert.Equal("", FakeHttp.Header(http.Seen[1].Request, "x-api-key"));
        Assert.Contains("user_1", http.Seen[1].Body);
    }

    [Fact]
    public async Task PortalOnlySessionIsNotAuthenticated()
    {
        using var client = Client(new FakeHttp(SessionRoutes(null)));
        var s = await client.StartSessionAsync();
        Assert.False(s.Authenticated);
        Assert.Null(s.UserId);
        Assert.Equal(SessionStatus.Active, s.Status);
    }

    [Fact]
    public async Task GetTokenApiError()
    {
        using var client = Client(new FakeHttp(SessionRoutes(null)), key: "wrong");
        var e = await Assert.ThrowsAsync<FinaticApiException>(() => client.GetTokenAsync());
        Assert.Equal("unauthorized", e.Code);
        Assert.Equal(401, (int)e.StatusCode);
        Assert.Equal("t", e.TraceId);
    }

    [Fact]
    public async Task GetPortalUrl()
    {
        using var client = Client(new FakeHttp(SessionRoutes(null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetPortalUrlAsync());
        await client.StartSessionAsync();
        var url = await client.GetPortalUrlAsync(new PortalOptions
        {
            Mode = "dark", Theme = "default", Brokers = new[] { "alpaca" }, Kind = "broker",
            AssetClasses = new[] { "equity", "crypto", "equity" }, Capabilities = new[] { "trading" },
            Stage = new[] { "production", "beta" }, Email = "a@b.co",
        });
        var q = FakeHttp.Query(new HttpRequestMessage(HttpMethod.Get, url));
        var want = new Dictionary<string, string>
        {
            ["x"] = "1", ["mode"] = "dark", ["theme"] = "default", ["type"] = "broker", ["asset_classes"] = "equity,crypto",
            ["functional_capabilities"] = "trading", ["stage"] = "production,beta", ["email"] = "a@b.co",
        };
        foreach (var (k, v) in want) Assert.Equal(v, q[k]);
        Assert.Equal("[\"alpaca\"]", Encoding.UTF8.GetString(Convert.FromBase64String(q["brokers"])));
    }

    [Fact]
    public void BuildPortalUrlCustomThemeAndInvalid()
    {
        var url = FinaticServerClient.BuildPortalUrl("https://connect.finatic.dev/p", new PortalOptions { CustomTheme = new Dictionary<string, object> { ["primary"] = "#000" } });
        var q = FakeHttp.Query(new HttpRequestMessage(HttpMethod.Get, url));
        Assert.Equal("custom", q["theme"]);
        Assert.Equal("{\"primary\":\"#000\"}", Encoding.UTF8.GetString(Convert.FromBase64String(q["themeObject"])));
        Assert.Throws<InvalidOperationException>(() => FinaticServerClient.BuildPortalUrl("not a url", new PortalOptions()));
    }

    [Fact]
    public void MaxRetriesFromEnvironment()
    {
        Environment.SetEnvironmentVariable("FINATIC_MAX_RETRIES", "5");
        try
        {
            using var client = new FinaticServerClient("k");
            Assert.Equal(5, client.MaxRetries);
            using var explicitClient = new FinaticServerClient("k", new FinaticClientOptions { MaxRetries = 1 });
            Assert.Equal(1, explicitClient.MaxRetries);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FINATIC_MAX_RETRIES", null);
        }
    }

    [Fact]
    public void SdkVersionMatchesPackage()
    {
        var version = typeof(SdkInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.StartsWith(SdkInfo.Version, version);
        Assert.Equal("Finatic.Server/" + SdkInfo.Version, SdkInfo.HeaderValue);
    }
}
