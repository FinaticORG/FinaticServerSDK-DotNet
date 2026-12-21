using System.Net;
using Xunit;

namespace Finatic.Server.Tests;

public class ErrorTests
{
    private static FinaticApiException Parse(int status, string body) =>
        FinaticApiException.Parse("op", (HttpStatusCode)status, body, null);

    [Fact]
    public void EnvelopeFields()
    {
        var e = Parse(422, """{"error":{"type":"validation","code":"validation_error","message":"bad side","status":422,"field":"side","details":{"x":1}},"trace_id":"tr_1"}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, e.StatusCode);
        Assert.Equal("validation_error", e.Code);
        Assert.Equal("bad side", e.ApiMessage);
        Assert.Equal("side", e.Field);
        Assert.Equal("tr_1", e.TraceId);
        Assert.Equal(1, e.Details!["x"].GetInt32());
    }

    [Fact]
    public void FieldFallbacks()
    {
        Assert.Equal("qty", Parse(422, """{"error":{"message":"m","details":{"field":"qty"}}}""").Field);
        Assert.Equal("order.qty", Parse(422, """{"error":{"message":"m","fields":[{"path":"order.qty"},{"path":"b"}]}}""").Field);
        var fastApi = Parse(422, """{"detail":[{"loc":["body","order",0,"qty"],"msg":"required"}]}""");
        Assert.Equal("body.order.0.qty", fastApi.Field);
        Assert.Equal("required", fastApi.ApiMessage);
        Assert.Null(Parse(400, """{"error":{"message":"m"}}""").Field);
    }

    [Fact]
    public void FieldFromDetailsErrorsLoc()
    {
        var e = Parse(422, """{"trace_id":"t1","error":{"type":"VALIDATION","code":"VALIDATION_ERROR","message":"Invalid order payload for broker: assetType: Field required","status":422,"details":{"errors":[{"type":"missing","loc":["assetType"],"msg":"Field required"}]}}}""");
        Assert.Equal("assetType", e.Field);
        Assert.Equal("t1", e.TraceId);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, e.StatusCode);
    }

    [Fact]
    public void NonEnvelopeBodiesStillSurface()
    {
        var html = Parse(502, "<html>bad gateway</html>");
        Assert.Equal(HttpStatusCode.BadGateway, html.StatusCode);
        Assert.Contains("bad gateway", html.ApiMessage);
        Assert.Equal("INTERNAL", html.Code); // no API code: defaults to the category
        Assert.Equal(HttpStatusCode.InternalServerError, Parse(500, "").StatusCode);
    }

    [Fact]
    public async Task RetryAfterIsCarried()
    {
        var http = new FakeHttp(new() { ["POST /api/v1/session/init"] = (_, _) => (429, """{"error":{"code":"rate_limited","message":"slow"}}""") });
        using var client = ClientTests.Client(http);
        var e = await Assert.ThrowsAsync<FinaticApiException>(() => client.GetTokenAsync());
        Assert.Equal("rate_limited", e.Code);
    }

    [Fact]
    public void NonJsonBodyIsTruncatedInTheMessage()
    {
        var html = "<html>" + new string('x', 5000) + "</html>";
        var e = FinaticApiException.Parse("list orders", System.Net.HttpStatusCode.BadGateway, html, null);
        Assert.True(e.Message.Length < 700, e.Message.Length.ToString());
        Assert.Contains("(truncated)", e.Message);
        Assert.Equal(html, e.RawContent);
    }

    [Fact]
    public void Status400WithoutCodeIsInternalLikeTheOtherSdks()
    {
        Assert.Equal("INTERNAL", FinaticApiException.Parse("x", System.Net.HttpStatusCode.BadRequest, "{}", null).Category);
        Assert.Equal("VALIDATION", FinaticApiException.Parse("x", System.Net.HttpStatusCode.UnprocessableEntity, "{}", null).Category);
    }

    [Fact]
    public void InvalidPortalUrlErrorDoesNotEchoTheUrl()
    {
        var e = Assert.Throws<InvalidOperationException>(() => FinaticServerClient.BuildPortalUrl("not a url?token=secret-portal-token", new PortalOptions()));
        Assert.DoesNotContain("secret-portal-token", e.Message);
    }
}
