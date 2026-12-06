using FS.Mediator.Internal;
using FS.Mediator.Features.Retry.Models.Enums;

namespace FS.Mediator.Features.Retry.Models.Options;

/// <summary>
/// Configuration options for streaming retry behavior.
/// 
/// Retry logic for streams is fundamentally different from regular requests because:
/// 1. Streams can partially succeed (yield some items before failing)
/// 2. Restarting an entire stream might be expensive or inappropriate
/// 3. State management becomes crucial (where do we resume from?)
/// 
/// These options help you configure retry behavior that makes sense for your specific streaming scenarios.
/// </summary>
public class StreamingRetryOptions
{
    /// <summary>
    /// Gets or sets the maximum number of retry attempts for a failed stream.
    /// Each retry attempt will restart the entire stream from the beginning.
    /// Default is 2 attempts (3 total including initial attempt).
    /// 
    /// Consider the cost of retrying: if your stream processes a million database records,
    /// retrying might be expensive. For such cases, you might prefer lower retry counts
    /// with better error handling in your stream handler.
    /// </summary>
    public int MaxRetryAttempts { get; set; } = 2;
    
    /// <summary>
    /// Gets or sets the initial delay before the first retry attempt.
    /// This delay helps avoid immediately retrying a failing operation,
    /// giving downstream services time to recover.
    /// Default is 2 seconds.
    /// 
    /// For database streams, consider longer delays (5-10 seconds) to allow
    /// database connection pools to recover. For in-memory operations,
    /// shorter delays (500ms-1s) might be appropriate.
    /// </summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromSeconds(2);
    
    /// <summary>
    /// Gets or sets the retry strategy for calculating delays between attempts.
    /// Different strategies work better for different failure scenarios:
    /// 
    /// - FixedDelay: Same delay between each retry (good for predictable failures)
    /// - ExponentialBackoff: Increasing delays (good for overloaded systems)
    /// - ExponentialBackoffWithJitter: Randomized increasing delays (best for high-concurrency)
    /// 
    /// Default is ExponentialBackoff, which works well for most streaming scenarios.
    /// </summary>
    public RetryStrategy RetryStrategy { get; set; } = RetryStrategy.ExponentialBackoff;
    
    /// <summary>
    /// Gets or sets the maximum total time to spend on retries for a single stream.
    /// Even if retry attempts remain, the operation will stop if this timeout is exceeded.
    /// Default is 5 minutes.
    /// 
    /// This is crucial for streaming operations because they can run for long periods.
    /// Set this based on your business requirements: batch processing might tolerate
    /// longer timeouts (30-60 minutes), while user-facing streams should be shorter (1-5 minutes).
    /// </summary>
    public TimeSpan MaxTotalRetryTime { get; set; } = TimeSpan.FromMinutes(5);
    
    /// <summary>
    /// Gets or sets a function to determine if an exception should trigger a retry.
    /// This is your "retry decision engine" that determines which exceptions are
    /// worth retrying and which should fail immediately.
    /// 
    /// Default behavior retries common transient exceptions like network timeouts
    /// and database connection issues, but not business logic exceptions.
    /// </summary>
    public Func<Exception, bool> ShouldRetryPredicate { get; set; } = DefaultShouldRetryPredicate;
    
    /// <summary>
    /// Gets or sets what the consumer receives when a failed stream is retried. Either way the upstream stream
    /// (handler and inner behaviors) runs again from its start; no handler support for seeking is involved.
    ///
    /// - <see cref="StreamingRetryStrategy.RestartFromBeginning"/>: every item of the new run is passed on. Items the
    ///   consumer already received before the failure are received again, so the consumer sees duplicates.
    /// - <see cref="StreamingRetryStrategy.ResumeFromLastPosition"/>: the first N items of the new run are dropped,
    ///   N being the number of items already passed to the consumer, so the consumer sees each position once.
    ///   This is correct only when the stream produces the same items in the same order on every run; otherwise
    ///   items are lost or the wrong ones are dropped. The upstream still re-produces the skipped items, so this
    ///   saves the consumer the duplicates, not the upstream the work.
    ///
    /// Default is RestartFromBeginning (unchanged behavior; consumers must tolerate duplicates).
    /// </summary>
    public StreamingRetryStrategy ResumeStrategy { get; set; } = StreamingRetryStrategy.RestartFromBeginning;
    
    private static bool DefaultShouldRetryPredicate(Exception exception)
    {
        // Network and connectivity issues - almost always worth retrying
        if (exception is System.Net.Http.HttpRequestException or 
            System.Net.Sockets.SocketException or 
            TaskCanceledException or 
            OperationCanceledException)
        {
            return true;
        }

        // Database-related transient issues
        if (exception.GetType().Name.Contains("Timeout") ||
            exception.GetType().Name.Contains("Connection") ||
            exception.GetType().Name.Contains("Deadlock", StringComparison.OrdinalIgnoreCase) ||
            exception.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Don't retry business logic exceptions, validation errors, or argument exceptions
        // These are likely permanent failures that won't be fixed by retrying
        return false;
    }

    /// <summary>
    /// Throws for values the behavior cannot work with: a negative <see cref="MaxRetryAttempts"/> (the stream would
    /// end empty without running), a negative <see cref="InitialDelay"/> (the delay throws or, at -1 ms, waits
    /// forever), a zero or negative <see cref="MaxTotalRetryTime"/> (every retry fails at once), or a null
    /// <see cref="ShouldRetryPredicate"/>. Undefined strategy values are accepted: they fall back to
    /// <see cref="InitialDelay"/> and <see cref="StreamingRetryStrategy.RestartFromBeginning"/>.
    /// </summary>
    internal void Validate()
    {
        OptionGuard.AtLeast(MaxRetryAttempts, 0, nameof(MaxRetryAttempts),
            "Streaming retry MaxRetryAttempts must be zero or greater (0 = no retries).");
        OptionGuard.NotNegative(InitialDelay, nameof(InitialDelay),
            "Streaming retry InitialDelay must be zero or greater.");
        OptionGuard.Positive(MaxTotalRetryTime, nameof(MaxTotalRetryTime),
            "Streaming retry MaxTotalRetryTime must be greater than zero; a zero budget would fail every retry.");
        OptionGuard.NotNull(ShouldRetryPredicate, nameof(ShouldRetryPredicate),
            "Streaming retry ShouldRetryPredicate must not be null.");
    }
}
