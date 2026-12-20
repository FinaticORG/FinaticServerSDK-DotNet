using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Xunit;

namespace Finatic.Server.Tests;

/// <summary>
/// The realtime client against the shared protocol simulator (a real WebSocket server, python3 only).
/// Scenarios and simulator are byte-identical copies from FinaticORG/.github sdk-conformance (spec:
/// realtime-protocol.md). A failure is a behaviour difference from the other SDKs' realtime clients:
/// fix the client, never loosen the scenario.
/// </summary>
public sealed class RealtimeSimulatorFixture : IDisposable
{
    private readonly Process _process;
    public int Port { get; }
    public HttpClient Http { get; } = new() { Timeout = TimeSpan.FromSeconds(10) };

    public RealtimeSimulatorFixture()
    {
        var script = Path.Combine(AppContext.BaseDirectory, "conformance", "realtime_sim.py");
        _process = Process.Start(new ProcessStartInfo("python3")
        {
            ArgumentList = { script, "--exit-on-stdin-close" },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("could not start python3 realtime_sim.py");
        Port = JsonDocument.Parse(_process.StandardOutput.ReadLine()!).RootElement.GetProperty("port").GetInt32();
    }

    public void Dispose()
    {
        try { _process.StandardInput.Close(); } catch (IOException) { /* gone */ }
        if (!_process.WaitForExit(10_000)) _process.Kill();
        _process.Dispose();
        Http.Dispose();
    }
}

public class RealtimeSimulatorTests : IClassFixture<RealtimeSimulatorFixture>
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);
    private static readonly JsonElement Root = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "conformance", "realtime-sim.json"))).RootElement.Clone();

    private readonly RealtimeSimulatorFixture _sim;
    public RealtimeSimulatorTests(RealtimeSimulatorFixture sim) => _sim = sim;

    public static IEnumerable<object[]> Scenarios() =>
        Root.GetProperty("scenarios").EnumerateArray().Select(s => new object[] { s.GetProperty("id").GetString()! });

    private static JsonElement Scenario(string id) =>
        Root.GetProperty("scenarios").EnumerateArray().First(s => s.GetProperty("id").GetString() == id);

    private static bool Subsequence(IEnumerable<string> wanted, IEnumerable<string> seen)
    {
        using var it = seen.GetEnumerator();
        return wanted.All(w => { while (it.MoveNext()) if (it.Current == w) return true; return false; });
    }

    private static async Task Until(Func<bool> condition, Func<string> what)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new Xunit.Sdk.XunitException("timed out waiting for " + what());
            await Task.Delay(10);
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Scenario_(string id)
    {
        var scenario = Scenario(id);
        var baseUrl = $"http://127.0.0.1:{_sim.Port}/scenarios/{id}";
        JsonElement Report() => JsonDocument.Parse(_sim.Http.GetStringAsync(baseUrl + "/report").GetAwaiter().GetResult()).RootElement.Clone();

        using var client = new RealtimeClient(new RealtimeClientOptions
        {
            GetTicket = async ct =>
            {
                using var response = await _sim.Http.PostAsync(baseUrl + "/ticket", new StringContent(""), ct);
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new FinaticApiException("create realtime ticket", response.StatusCode, null, "ticket request failed", null, "");
                var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement;
                return new RealtimeTicket(body.GetProperty("ticket").GetString()!, body.GetProperty("url").GetString()!);
            },
        });
        var delivered = new List<string>();
        var statuses = new List<string>();
        var errors = new List<RealtimeError>();
        var gaps = new List<RealtimeResumeGap>();
        var subs = new Dictionary<string, RealtimeSubscription>();
        client.OnStatusChange += (s, _) => { lock (statuses) statuses.Add(s.ToString().ToLowerInvariant()); };
        client.OnError += e => { lock (errors) errors.Add(e); };
        client.OnResumeGap += g => { lock (gaps) gaps.Add(g); };

        try
        {
            foreach (var step in scenario.GetProperty("client").GetProperty("steps").EnumerateArray())
            {
                var prop = step.EnumerateObject().Single();
                switch (prop.Name)
                {
                    case "subscribe":
                        var arg = prop.Value;
                        var events = arg.TryGetProperty("events", out var ev) ? ev.EnumerateArray().Select(x => x.GetString()!).ToList() : null;
                        var accounts = arg.TryGetProperty("accounts", out var ac) ? ac.EnumerateArray().Select(x => x.GetString()!).ToList() : null;
                        var count = arg.TryGetProperty("count", out var c) ? c.GetInt32() : 1;
                        for (var i = 0; i < count; i++)
                        {
                            var sub = client.Subscribe(events, accounts, (RealtimeMessage m) =>
                            {
                                lock (delivered) delivered.Add($"{m.SubscriptionId}:{m.EventId}");
                            });
                            subs[sub.Id] = sub;
                        }
                        break;
                    case "unsubscribe":
                        subs[prop.Value.GetString()!].Unsubscribe();
                        break;
                    case "sleep_ms":
                        await Task.Delay(prop.Value.GetInt32());
                        break;
                    case "await":
                        var cond = prop.Value.EnumerateObject().Single();
                        var wanted = cond.Value;
                        Func<bool> check = cond.Name switch
                        {
                            "status" => () => client.Status.ToString().ToLowerInvariant() == wanted.GetString(),
                            "delivered" => () => { lock (delivered) return delivered.Count >= wanted.GetInt32(); },
                            "gaps" => () => { lock (gaps) return gaps.Count >= wanted.GetInt32(); },
                            "errors" => () => { lock (errors) return errors.Count >= wanted.GetInt32(); },
                            "sockets_opened" => () => Report().GetProperty("sockets_opened").GetInt32() >= wanted.GetInt32(),
                            "sim_done" => () => Report().GetProperty("done").GetBoolean(),
                            _ => throw new Xunit.Sdk.XunitException("unknown await " + cond.Name),
                        };
                        await Until(check, () => $"{cond.Name}={wanted} (statuses [{string.Join(",", statuses)}], delivered {delivered.Count}, report {Report()})");
                        break;
                    default:
                        throw new Xunit.Sdk.XunitException("unknown client step " + step);
                }
            }

            await Task.Delay(50);
            var sim = Report();
            var expect = scenario.GetProperty("expect");
            Assert.Empty(sim.GetProperty("violations").EnumerateArray());
            Assert.True(sim.GetProperty("done").GetBoolean(), sim.ToString());
            if (expect.TryGetProperty("delivered", out var wantDelivered))
                Assert.Equal(wantDelivered.EnumerateArray().Select(x => x.GetString()), delivered);
            if (expect.TryGetProperty("delivered_count", out var wantCount))
                Assert.Equal(wantCount.GetInt32(), delivered.Count);
            if (expect.TryGetProperty("delivered_last", out var wantLast))
            {
                var tail = wantLast.EnumerateArray().Select(x => x.GetString()!).ToList();
                Assert.Equal(tail, delivered.Skip(delivered.Count - tail.Count));
            }
            if (expect.TryGetProperty("final_status", out var wantFinal))
                Assert.Equal(wantFinal.GetString(), client.Status.ToString().ToLowerInvariant());
            if (expect.TryGetProperty("error", out var wantError))
            {
                var wantCode = wantError.GetProperty("code");
                Assert.Equal(wantCode.ValueKind == JsonValueKind.String ? wantCode.GetString() : wantCode.GetRawText(), client.Error?.Code);
            }
            if (expect.TryGetProperty("errors", out var wantErrors))
            {
                var list = wantErrors.EnumerateArray().ToList();
                Assert.Equal(list.Count, errors.Count);
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i].TryGetProperty("code", out var code)) Assert.Equal(code.ValueKind == JsonValueKind.String ? code.GetString() : code.GetRawText(), errors[i].Code);
                    if (list[i].TryGetProperty("subscriptionId", out var sid)) Assert.Equal(sid.GetString(), errors[i].SubscriptionId);
                }
            }
            if (expect.TryGetProperty("gaps", out var wantGaps))
            {
                var list = wantGaps.EnumerateArray().ToList();
                Assert.Equal(list.Count, gaps.Count);
                for (var i = 0; i < list.Count; i++)
                {
                    Assert.Equal(list[i].GetProperty("action").GetString(), gaps[i].Action);
                    Assert.Equal(list[i].GetProperty("fromSequence").GetInt64(), gaps[i].FromSequence);
                    Assert.Equal(list[i].GetProperty("latestSequence").GetInt64(), gaps[i].LatestSequence);
                    var earliest = list[i].GetProperty("earliestSequence");
                    Assert.Equal(earliest.ValueKind == JsonValueKind.Null ? (long?)null : earliest.GetInt64(), (long?)gaps[i].EarliestSequence);
                }
            }
            if (expect.TryGetProperty("statuses_in_order", out var wantStatuses))
                Assert.True(Subsequence(wantStatuses.EnumerateArray().Select(x => x.GetString()!), statuses), string.Join(",", statuses));
            if (expect.TryGetProperty("max_reconnect_delay_ms", out var ceilings))
            {
                var delays = sim.GetProperty("reconnect_delays_ms").EnumerateArray().Select(x => x.GetDouble()).ToList();
                var limits = ceilings.EnumerateArray().ToList();
                for (var i = 0; i < Math.Min(delays.Count, limits.Count); i++)
                    if (limits[i].ValueKind != JsonValueKind.Null) Assert.True(delays[i] <= limits[i].GetDouble(), sim.GetProperty("reconnect_delays_ms").ToString());
            }
            if (expect.TryGetProperty("sim", out var wantSim))
                foreach (var field in wantSim.EnumerateObject())
                    Assert.True(JsonEquals(field.Value, sim.GetProperty(field.Name)), $"{field.Name}: want {field.Value} got {sim}");
        }
        finally
        {
            client.Close();
        }
    }

    private static bool JsonEquals(JsonElement a, JsonElement b) => a.GetRawText() == b.GetRawText();
}
