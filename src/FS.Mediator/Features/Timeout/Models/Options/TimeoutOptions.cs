namespace FS.Mediator.Features.Timeout.Models.Options;

/// <summary>
/// Configuration options for the timeout behavior.
///
/// These options define the time limit for request processing. Think of this as
/// setting a cooking timer - if the dish isn't ready when the timer rings,
/// something has gone wrong and we should stop waiting rather than burn the house down.
///
/// The timeout creates a linked <see cref="System.Threading.CancellationTokenSource"/>
/// that combines the caller's cancellation token with a time-based cancellation.
/// When the timeout expires, an <see cref="Exceptions.MediatorTimeoutException"/> is thrown
/// with details about which request timed out and the configured duration.
///
/// Choosing the right timeout value is critical:
/// - **Too short**: Legitimate operations are cancelled prematurely
/// - **Too long**: Failed operations tie up resources unnecessarily
/// - **Just right**: Failed operations are detected quickly while normal operations complete
///
/// Use <see cref="Enums.TimeoutPreset"/> for common scenarios or set
/// <see cref="DefaultTimeout"/> directly for custom values.
/// </summary>
public class TimeoutOptions
{
    /// <summary>
    /// Gets or sets the default timeout duration for requests.
    /// When a request exceeds this duration, an <see cref="Exceptions.MediatorTimeoutException"/>
    /// is thrown with the request type and configured timeout for diagnostic purposes.
    /// Defaults to 30 seconds, which works well for most web application operations.
    /// </summary>
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
