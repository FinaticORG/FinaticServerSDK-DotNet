// Smoke test against the Prism mock (mock/run.sh server). CI runs it.
using Finatic.Server;

try
{
    using var client = new FinaticServerClient("mock-key", new FinaticClientOptions
    {
        BaseUrl = Environment.GetEnvironmentVariable("FINATIC_BASE_URL") ?? "http://127.0.0.1:4010",
        MaxRetries = 0,
    });
    var token = await client.GetTokenAsync();
    var session = await client.StartSessionAsync();
    var portalUrl = await client.GetPortalUrlAsync(new PortalOptions { Mode = "dark" });
    var accounts = (await client.Accounts.ListAccountsAsync()).Ok()?.Success?.Data ?? new();
    if (token != "ott_mock_123" || session.SessionId != "sess_mock_123" || !portalUrl.Contains("mode=dark") || accounts.Count != 2)
    {
        Console.WriteLine($"SMOKE FAIL: unexpected values {token} {session.SessionId} {portalUrl} {accounts.Count}");
        return 1;
    }
    Console.WriteLine("SMOKE OK csharp");
    return 0;
}
catch (Exception e)
{
    Console.WriteLine($"SMOKE FAIL: {e}");
    return 1;
}
