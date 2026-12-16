namespace Jellyfin.Plugin.SubsRo.Exceptions;

/// <summary>
/// Thrown when the Subs.ro API refuses the API key: it is missing, unknown or disabled.
/// </summary>
public class InvalidApiKeyException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="InvalidApiKeyException"/> class.
    /// </summary>
    /// <param name="message">The API's error message, if it sent one.</param>
    public InvalidApiKeyException(string? message = null)
        : base(message ?? "Subs.ro rejected the API key") { }
}
