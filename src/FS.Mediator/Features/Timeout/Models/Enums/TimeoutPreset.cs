namespace FS.Mediator.Features.Timeout.Models.Enums;

/// <summary>
/// Predefined timeout configurations for common operational scenarios.
///
/// Think of these presets like speed limits on different types of roads:
/// - A **school zone** (QuickResponse) has strict, short limits for safety
/// - A **city road** (Standard) has reasonable limits for everyday traffic
/// - A **highway** (LongRunning) allows faster, longer journeys
/// - A **freight corridor** (Batch) is designed for heavy, long-haul transport
/// - A **international crossing** (ExternalApi) accounts for border checks and delays
///
/// Each preset represents a battle-tested timeout value optimized for its scenario.
/// Using presets ensures consistency across your application and saves you from
/// having to research appropriate timeout values for each operation type.
///
/// If none of these presets fit your needs, use the
/// <see cref="Options.TimeoutOptions.DefaultTimeout"/> property to configure a custom value.
/// </summary>
public enum TimeoutPreset
{
    /// <summary>
    /// Quick response timeout for operations that should complete almost instantly.
    /// Configuration: 5 second timeout.
    ///
    /// Best for:
    /// - Cache lookups and in-memory calculations
    /// - Simple CRUD reads from fast databases
    /// - Health check endpoints
    /// - Configuration lookups
    ///
    /// If an operation can't complete in 5 seconds, it's likely experiencing
    /// a systemic issue (deadlock, resource exhaustion) rather than just being slow.
    /// </summary>
    QuickResponse,

    /// <summary>
    /// Standard timeout suitable for most request/response operations.
    /// Configuration: 30 second timeout.
    ///
    /// Best for:
    /// - Database queries with moderate complexity
    /// - Typical REST API calls
    /// - Form submissions and data mutations
    /// - Most business logic operations
    ///
    /// This is the default timeout and works well for the vast majority of
    /// web application operations. It's long enough to handle occasional
    /// database contention but short enough to provide reasonable user experience.
    /// </summary>
    Standard,

    /// <summary>
    /// Extended timeout for operations that require significant processing time.
    /// Configuration: 2 minute timeout.
    ///
    /// Best for:
    /// - Report generation and complex aggregations
    /// - File processing and document conversion
    /// - Multi-step workflows with several I/O operations
    /// - Search operations across large datasets
    ///
    /// Use this when you know the operation legitimately takes longer than 30 seconds
    /// but should still have an upper bound to prevent runaway processing.
    /// </summary>
    LongRunning,

    /// <summary>
    /// Extended timeout for batch and bulk operations.
    /// Configuration: 10 minute timeout.
    ///
    /// Best for:
    /// - Data migrations and bulk imports/exports
    /// - ETL (Extract-Transform-Load) operations
    /// - Batch email sending or notification dispatch
    /// - Large file uploads with server-side processing
    ///
    /// This generous timeout acknowledges that batch operations process
    /// potentially millions of records and need substantial time to complete.
    /// Consider using streaming instead if the operation can be broken into
    /// incremental chunks.
    /// </summary>
    Batch,

    /// <summary>
    /// Timeout optimized for external API calls with network latency considerations.
    /// Configuration: 15 second timeout.
    ///
    /// Best for:
    /// - Third-party API integrations (payment gateways, shipping providers)
    /// - Microservice-to-microservice communication
    /// - External identity provider calls
    /// - Cloud service API calls (storage, messaging, etc.)
    ///
    /// This timeout accounts for network round-trip latency, DNS resolution,
    /// TLS handshake, and typical API processing time. It's deliberately shorter
    /// than Standard because external API failures should be detected quickly
    /// to enable fallback strategies.
    /// </summary>
    ExternalApi
}
