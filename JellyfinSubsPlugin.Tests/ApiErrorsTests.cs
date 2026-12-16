using System.Net;
using Jellyfin.Plugin.SubsRo.Exceptions;
using Jellyfin.Plugin.SubsRo.Utilities;
using Xunit;

namespace Jellyfin.Plugin.SubsRo.Tests;

public class ApiErrorsTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public void AuthFailure_IsInvalidApiKey(HttpStatusCode status)
    {
        Assert.Throws<InvalidApiKeyException>(() => ApiErrors.ThrowIfRefused(status, ""));
    }

    [Fact]
    public void InvalidApiKey_UsesTheMessageOfTheResponse()
    {
        var ex = Assert.Throws<InvalidApiKeyException>(() =>
            ApiErrors.ThrowIfRefused(
                HttpStatusCode.Forbidden,
                """{"status":403,"message":"Invalid API key"}"""
            )
        );

        Assert.Equal("Invalid API key", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Forbidden</html>")]
    [InlineData("""{"status":403}""")]
    public void InvalidApiKey_WithoutAMessage_UsesTheDefault(string body)
    {
        var ex = Assert.Throws<InvalidApiKeyException>(() =>
            ApiErrors.ThrowIfRefused(HttpStatusCode.Unauthorized, body)
        );

        Assert.Equal("Subs.ro rejected the API key", ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData((HttpStatusCode)599)]
    public void ServerError_IsServiceUnavailable(HttpStatusCode status)
    {
        var ex = Assert.Throws<ServiceUnavailableException>(() =>
            ApiErrors.ThrowIfRefused(status, "")
        );

        Assert.Equal(status, ex.StatusCode);
        Assert.Contains(((int)status).ToString(), ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData((HttpStatusCode)499)]
    public void OtherFailures_AreLeftToTheCaller(HttpStatusCode status)
    {
        ApiErrors.ThrowIfRefused(status, "");
    }

    [Fact]
    public void ServiceUnavailable_WithoutAResponse_SaysItCouldNotBeReached()
    {
        var inner = new HttpRequestException("connection refused");

        var ex = new ServiceUnavailableException(null, innerException: inner);

        Assert.Null(ex.StatusCode);
        Assert.Equal("Subs.ro could not be reached", ex.Message);
        Assert.Same(inner, ex.InnerException);
    }

    [Theory]
    [InlineData("""{"message":"Daily quota exceeded"}""", "Daily quota exceeded")]
    [InlineData("""{"Message":"x"}""", "x")]
    [InlineData("""{}""", null)]
    [InlineData("not json", null)]
    [InlineData("", null)]
    public void ReadMessage(string body, string? expected)
    {
        Assert.Equal(expected, ApiErrors.ReadMessage(body));
    }
}
