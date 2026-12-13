// Quick start: mint a token for a Client SDK, start a session, read accounts.
//   FINATIC_API_KEY=fntc_sandbox_... dotnet run --project examples/Quickstart
using Finatic.Server;
using Finatic.Server.Model;

using var client = new FinaticServerClient(
    Environment.GetEnvironmentVariable("FINATIC_API_KEY")!,
    new FinaticClientOptions { Environment = FinaticEnvironment.Sandbox });

// Browser/mobile Client SDKs: hand them this 90-second token, never the API key.
var token = await client.GetTokenAsync();
Console.WriteLine($"one-time token: {token}");

// Redirect flow: start a portal session, then send the user to Connect.
await client.StartSessionAsync();
var portalUrl = await client.GetPortalUrlAsync(new PortalOptions { Mode = "dark" });
Console.WriteLine($"send the user to: {portalUrl}");

// After account.grant.created, start a session for that portal user and read.
var userId = Environment.GetEnvironmentVariable("FINATIC_USER_ID");
if (string.IsNullOrEmpty(userId)) return;
var session = await client.StartSessionAsync(userId);
if (!session.Authenticated) throw new InvalidOperationException($"session is {session.Status}, not authenticated");

var accounts = (await client.Accounts.ListAccountsAsync()).Ok()?.Success?.Data ?? new();
foreach (var account in accounts)
{
    var accountId = Guid.Parse(account["accountId"].ToString()!);
    Console.WriteLine($"account {accountId}");
    await foreach (var position in client.IteratePositionsAsync(accountId))
        Console.WriteLine($"  position {position.SecurityId}");
}
