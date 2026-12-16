using System.Net;

namespace Jellyfin.Plugin.SubsRo.Exceptions;

/// <summary>
/// Thrown when the Subs.ro API can't answer: it replied with a server error (HTTP 500 or
/// above), or it could not be reached at all.
/// </summary>
public class ServiceUnavailableException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ServiceUnavailableException"/> class.
    /// </summary>
    /// <param name="statusCode">The HTTP status code, or null if there was no response.</param>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The error that stopped the request, if any.</param>
    public ServiceUnavailableException(
        HttpStatusCode? statusCode,
        string? message = null,
        Exception? innerException = null
    )
        : base(
            message
                ?? (
                    statusCode.HasValue
                        ? $"Subs.ro is unavailable ({(int)statusCode.Value})"
                        : "Subs.ro could not be reached"
                ),
            innerException
        )
    {
        StatusCode = statusCode;
    }

    /// <summary>
    /// Gets the HTTP status code of the response, or null if there was none.
    /// </summary>
    public HttpStatusCode? StatusCode { get; }
}
