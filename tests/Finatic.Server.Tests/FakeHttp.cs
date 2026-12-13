using System.Net;
using System.Text;
using System.Text.Json;

namespace Finatic.Server.Tests;

/// <summary>Routes "METHOD /path" to a responder and records every request.</summary>
public sealed class FakeHttp : HttpMessageHandler
{
    public delegate (int Status, string Body) Route(HttpRequestMessage request, string? body);

    private readonly Dictionary<string, Route> _routes;
    public List<(HttpRequestMessage Request, string? Body)> Seen { get; } = new();

    public FakeHttp(Dictionary<string, Route> routes) => _routes = routes;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Seen.Add((request, body));
        var key = request.Method.Method + " " + request.RequestUri!.AbsolutePath;
        if (!_routes.TryGetValue(key, out var route)) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
        var (status, text) = route(request, body);
        return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }

    public static string Envelope(object? data, object? meta = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["success"] = new Dictionary<string, object?> { ["data"] = data, ["meta"] = meta }, ["error"] = null, ["trace_id"] = "t" });

    public static string Header(HttpRequestMessage r, string name) =>
        r.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : "";

    public static Dictionary<string, string> Query(HttpRequestMessage r) =>
        r.RequestUri!.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : "");
}
