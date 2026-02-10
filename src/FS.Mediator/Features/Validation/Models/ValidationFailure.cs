using FS.Mediator.Features.Validation.Models.Enums;

namespace FS.Mediator.Features.Validation.Models;

/// <summary>
/// Represents a single validation failure with comprehensive information about what failed,
/// why it failed, and the severity of the failure.
///
/// Think of a ValidationFailure like a detailed inspection report item. When a building
/// inspector finds an issue, they don't just say "problem found" - they document:
/// - **Where** the problem is (PropertyName - "3rd floor, east wing, beam #7")
/// - **What's wrong** (ErrorMessage - "Load-bearing capacity below minimum threshold")
/// - **What was found** (AttemptedValue - "Current capacity: 500kg, Required: 1000kg")
/// - **Reference code** (ErrorCode - "STRUCT-2024-B7" for programmatic tracking)
/// - **How serious** (Severity - Critical vs. Minor vs. Informational)
///
/// This rich information model enables:
/// - Detailed API error responses that help clients fix their requests
/// - Programmatic error handling using ErrorCode for specific failure types
/// - Severity-based filtering so warnings don't block valid requests
/// - Debugging with AttemptedValue showing exactly what was submitted
///
/// ValidationFailure instances are collected by validators and aggregated by the
/// validation behavior to determine whether a request should proceed or be rejected.
/// </summary>
public class ValidationFailure
{
    /// <summary>
    /// Gets or sets the name of the property that failed validation.
    /// This should match the property name on the request object for easy correlation.
    ///
    /// For nested properties, use dot notation (e.g., "Address.ZipCode").
    /// For collection items, use bracket notation (e.g., "Items[0].Quantity").
    /// </summary>
    public string PropertyName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the human-readable error message describing the validation failure.
    /// This message should be suitable for displaying to end users in API responses
    /// or UI validation summaries.
    ///
    /// Best practice: Write messages that tell the user how to fix the problem,
    /// not just what's wrong. For example, prefer "'Email' must be a valid email address"
    /// over "'Email' is invalid".
    /// </summary>
    public string ErrorMessage { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the value that was attempted for the property.
    /// This provides context for debugging and error reporting by showing exactly
    /// what value was submitted that caused the validation failure.
    ///
    /// Be cautious with sensitive data - avoid storing passwords, tokens, or PII
    /// in this field as it may appear in logs and error responses.
    /// </summary>
    public object? AttemptedValue { get; set; }

    /// <summary>
    /// Gets or sets a machine-readable error code for programmatic error handling.
    /// Error codes enable API consumers to handle specific validation failures
    /// without parsing human-readable messages.
    ///
    /// Recommended convention: Use domain-prefixed codes like "USER_EMAIL_INVALID"
    /// or "ORDER_QUANTITY_EXCEEDED" for easy categorization and filtering.
    /// </summary>
    public string? ErrorCode { get; set; }

    /// <summary>
    /// Gets or sets the severity of the validation failure.
    /// Only <see cref="ValidationSeverity.Error"/> failures prevent request processing.
    /// <see cref="ValidationSeverity.Warning"/> failures are logged but allow the request to continue.
    /// <see cref="ValidationSeverity.Info"/> failures are debug-logged for diagnostics only.
    /// Defaults to <see cref="ValidationSeverity.Error"/>.
    /// </summary>
    public ValidationSeverity Severity { get; set; } = ValidationSeverity.Error;
}
