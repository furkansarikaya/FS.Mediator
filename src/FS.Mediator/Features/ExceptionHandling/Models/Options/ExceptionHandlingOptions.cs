namespace FS.Mediator.Features.ExceptionHandling.Models.Options;

/// <summary>
/// Configuration options for the centralized exception handling behavior.
///
/// These options control the fundamental behavior of exception handling across your
/// entire mediator pipeline. Think of them as the "exception policy" for your application:
///
/// - **RethrowUnhandledExceptions**: Should unhandled exceptions bubble up? (default: yes)
///   Set to false for "swallow and log" behavior in fire-and-forget scenarios.
///
/// - **LogHandledExceptions**: Should we log exceptions that handlers resolved? (default: yes)
///   Useful for monitoring how often recovery paths are triggered.
///
/// - **LogUnhandledExceptions**: Should we log exceptions that no handler caught? (default: yes)
///   Critical for production debugging and alerting.
///
/// The combination of these settings enables different exception handling philosophies:
/// - **Strict** (all true): Full visibility, exceptions propagate if unhandled
/// - **Resilient** (rethrow false): Swallow unhandled exceptions, log everything
/// - **Quiet** (logs false): Minimal logging, rely on outer middleware for reporting
/// </summary>
public class ExceptionHandlingOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether unhandled exceptions should be rethrown.
    ///
    /// When <c>true</c> (default), exceptions that are not handled by any
    /// <see cref="Core.IExceptionHandler{TRequest,TResponse,TException}"/> will be rethrown,
    /// allowing outer middleware or global exception handlers to catch them.
    ///
    /// When <c>false</c>, unhandled exceptions are swallowed after logging. This is useful
    /// for fire-and-forget operations, background processing, or scenarios where you want
    /// the pipeline to return <c>default(TResponse)</c> on failure rather than throwing.
    ///
    /// Warning: Setting this to <c>false</c> can mask serious errors. Only use this
    /// when you have comprehensive logging and monitoring in place.
    /// </summary>
    public bool RethrowUnhandledExceptions { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether handled exceptions should be logged.
    /// When <c>true</c> (default), a warning-level log entry is created every time an
    /// exception handler successfully provides a recovery response. This is valuable
    /// for monitoring how often your recovery paths are triggered - a sudden spike
    /// might indicate an underlying service degradation.
    /// </summary>
    public bool LogHandledExceptions { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether unhandled exceptions should be logged.
    /// When <c>true</c> (default), an error-level log entry is created for exceptions
    /// that no handler was able to resolve. This is critical for production debugging
    /// and should almost always remain enabled.
    /// </summary>
    public bool LogUnhandledExceptions { get; set; } = true;
}
