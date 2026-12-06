namespace FS.Mediator.Features.Retry.Models.Enums;

/// <summary>
/// Defines different strategies for resuming failed streams.
/// </summary>
public enum StreamingRetryStrategy
{
    /// <summary>
    /// Restart the stream from the beginning and pass every item of the new run to the consumer.
    /// Items the consumer already received before the failure are received again (duplicates), so the consumer
    /// must tolerate or de-duplicate them. This is the default.
    /// Best for: idempotent consumers, or streams whose items may differ between runs.
    /// </summary>
    RestartFromBeginning,

    /// <summary>
    /// Restart the stream from the beginning but drop the first N items of the new run, N being the number of items
    /// the consumer already received, so the consumer sees each position exactly once.
    /// Correct only for streams that produce the same items in the same order on every run (deterministic, stable
    /// ordering); for any other stream items are lost or the wrong ones are dropped. No handler support is needed,
    /// but the upstream re-produces the skipped items on every retry.
    /// </summary>
    ResumeFromLastPosition
}
