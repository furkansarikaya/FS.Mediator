namespace FS.Mediator.Features.Timeout.Models.Options;

/// <summary>
/// Options for the streaming timeout behavior (<c>AddStreamingTimeoutBehavior</c>).
/// It is a separate type from <see cref="TimeoutOptions"/> so that the request behavior and the streaming behavior
/// keep independent settings when both are registered.
/// </summary>
public class StreamingTimeoutOptions : TimeoutOptions
{
}
