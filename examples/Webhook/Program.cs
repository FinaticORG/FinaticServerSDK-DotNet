// Webhook receiver: verify the signature and replay window, dedupe on eventId.
//   FINATIC_WEBHOOK_SECRET=... dotnet run --project examples/Webhook
using System.Collections.Concurrent;
using Finatic.Server;

var secret = Environment.GetEnvironmentVariable("FINATIC_WEBHOOK_SECRET") ?? "";
var seen = new ConcurrentDictionary<string, bool>(); // use a durable store in production
var app = WebApplication.Create(args);

app.MapPost("/webhooks/finatic", async (HttpRequest request) =>
{
    using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer); // raw bytes, before any JSON parsing
    WebhookEvent ev;
    try
    {
        ev = FinaticWebhooks.Verify(buffer.ToArray(),
            request.Headers.Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key, h.Value.Select(v => v ?? ""))), secret);
    }
    catch (WebhookVerificationException e)
    {
        return Results.BadRequest(e.Reason);
    }
    if (!seen.TryAdd(ev.EventId, true)) return Results.Ok();
    Console.WriteLine($"{ev.EventType} {ev.EventId}");
    if (ev.SyncSummary != null) Console.WriteLine($"  batch {ev.SyncSummary.BatchId} -> {ev.SyncSummary.Result.ResourceUrl}");
    return Results.Ok();
});

app.Run("http://0.0.0.0:8080");
