namespace Jellyfin.Plugin.SubsRo.Exceptions;

/// <summary>
/// Thrown when the Subs.ro API refuses a request because the quota or rate limit is used up.
/// </summary>
public class QuotaExceededException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="QuotaExceededException"/> class.
    /// </summary>
    /// <param name="retryAfter">How long the API asked us to wait, if it said.</param>
    /// <param name="message">The API's error message.</param>
    public QuotaExceededException(TimeSpan? retryAfter, string? message)
        : base(message ?? "Subs.ro API quota exceeded")
    {
        RetryAfter = retryAfter;
    }

    /// <summary>
    /// Gets how long the API asked us to wait before retrying, if it said.
    /// </summary>
    public TimeSpan? RetryAfter { get; }
}
