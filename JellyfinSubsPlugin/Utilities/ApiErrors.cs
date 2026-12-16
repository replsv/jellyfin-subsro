using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.SubsRo.Exceptions;
using Jellyfin.Plugin.SubsRo.Models;

namespace Jellyfin.Plugin.SubsRo.Utilities;

/// <summary>
/// Turns a failed Subs.ro response into the exception that says what went wrong.
/// </summary>
internal static class ApiErrors
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Throws if the response says the key is bad or the service is down. Quota errors are
    /// handled before this. Other failures, like a 404 for a subtitle that doesn't exist, are an
    /// answer and not an error, so they are left to the caller.
    /// </summary>
    /// <param name="statusCode">The HTTP status code of the failed response.</param>
    /// <param name="content">The response body.</param>
    /// <exception cref="InvalidApiKeyException">The API key was refused (401, 403).</exception>
    /// <exception cref="ServiceUnavailableException">The service answered with a server error (500 and above).</exception>
    public static void ThrowIfRefused(HttpStatusCode statusCode, string content)
    {
        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new InvalidApiKeyException(ReadMessage(content));
        }

        if ((int)statusCode >= 500)
        {
            throw new ServiceUnavailableException(statusCode);
        }
    }

    /// <summary>
    /// Reads the <c>message</c> of an error response.
    /// </summary>
    /// <param name="content">The response body.</param>
    /// <returns>The message, or null if the body has none or isn't JSON.</returns>
    public static string? ReadMessage(string content)
    {
        try
        {
            return JsonSerializer.Deserialize<BaseResponse>(content, JsonOptions)?.Message;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
