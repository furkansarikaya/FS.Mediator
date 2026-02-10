namespace FS.Mediator.Features.Validation.Models.Enums;

/// <summary>
/// Defines the severity level of a validation failure, controlling how the validation
/// pipeline responds to each type of issue discovered during request validation.
///
/// Think of this like a hospital triage system:
/// - **Error**: The patient needs immediate surgery (request is blocked)
/// - **Warning**: The patient has symptoms worth noting (logged, but treatment continues)
/// - **Info**: A routine observation for the medical record (debug-logged for diagnostics)
///
/// This severity system enables a nuanced approach to validation where not every
/// issue needs to stop the entire request pipeline. For example, a missing required
/// field is an Error, but a field value that's technically valid but unusual might
/// be a Warning that operators should be aware of.
///
/// Only <see cref="Error"/>-level failures cause a <see cref="Exceptions.ValidationException"/>
/// to be thrown. Warning and Info level failures are logged but allow the request to proceed.
/// </summary>
public enum ValidationSeverity
{
    /// <summary>
    /// A critical validation failure that prevents the request from being processed.
    ///
    /// Error-level failures are like a locked gate - the request cannot pass through
    /// until the issue is resolved. When one or more Error-level failures are found,
    /// the validation behavior throws a <see cref="Exceptions.ValidationException"/>
    /// containing all error details, and the request never reaches its handler.
    ///
    /// Use this for:
    /// - Required fields that are missing or empty
    /// - Values that violate business rules (e.g., negative quantities)
    /// - Format violations (e.g., invalid email addresses)
    /// - Security constraints (e.g., unauthorized resource access attempts)
    /// </summary>
    Error,

    /// <summary>
    /// A non-blocking validation concern that is logged at Warning level for operational visibility.
    ///
    /// Warning-level failures are like a yellow traffic light - they signal caution but
    /// don't stop the flow. The request continues processing, but operators and monitoring
    /// systems are alerted to the potential issue.
    ///
    /// Use this for:
    /// - Deprecated field values that still work but should be updated
    /// - Values that are technically valid but unusually large or small
    /// - Missing optional fields that could improve processing quality
    /// - Soft business rule violations that don't prevent the operation
    /// </summary>
    Warning,

    /// <summary>
    /// An informational validation message logged at Debug level for development diagnostics.
    ///
    /// Info-level failures are like footnotes in a report - they provide additional
    /// context for developers during debugging but have no impact on processing.
    /// These messages are typically only visible when debug logging is enabled.
    ///
    /// Use this for:
    /// - Field normalization notifications (e.g., "trimmed whitespace from Name")
    /// - Default value applications (e.g., "PageSize defaulted to 20")
    /// - Validation path decisions (e.g., "using legacy validation rules for v1 client")
    /// </summary>
    Info
}
