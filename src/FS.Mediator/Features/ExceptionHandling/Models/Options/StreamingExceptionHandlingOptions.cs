namespace FS.Mediator.Features.ExceptionHandling.Models.Options;

/// <summary>
/// Options for the streaming exception handling behavior (<c>AddStreamingExceptionHandlingBehavior</c>).
/// It is a separate type from <see cref="ExceptionHandlingOptions"/> so that the request behavior and the streaming behavior
/// keep independent settings when both are registered.
/// </summary>
public class StreamingExceptionHandlingOptions : ExceptionHandlingOptions
{
}
