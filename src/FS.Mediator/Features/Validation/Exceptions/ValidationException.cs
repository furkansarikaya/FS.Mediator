using FS.Mediator.Features.Validation.Models;

namespace FS.Mediator.Features.Validation.Exceptions;

/// <summary>
/// Exception thrown when request validation fails with one or more error-level failures.
///
/// Think of this exception as a customs checkpoint rejection notice. When goods (your request)
/// arrive at the border (the validation behavior), they are inspected against regulations.
/// If violations are found, a detailed rejection notice is issued that includes:
/// 1. A complete list of every violation found (<see cref="Failures"/>)
/// 2. A convenient lookup by property (<see cref="FailuresByProperty"/>)
///
/// This structured approach enables rich error handling patterns:
/// - **API Controllers** can map failures to RFC 7807 Problem Details responses
/// - **Minimal API Endpoints** can return TypedResults.ValidationProblem(exception.FailuresByProperty)
/// - **gRPC Services** can translate failures to google.rpc.BadRequest detail messages
/// - **Message Handlers** can route failed messages to dead-letter queues with full context
///
/// The exception contains only <see cref="Models.Enums.ValidationSeverity.Error"/>-level
/// failures. Warning and Info-level failures are logged by the validation behavior
/// but do not contribute to this exception.
/// </summary>
public class ValidationException : Exception
{
    /// <summary>
    /// Initializes a new instance of <see cref="ValidationException"/> with the specified validation failures.
    /// The failures are also indexed by property name for convenient lookup when building error responses.
    /// </summary>
    /// <param name="failures">The collection of error-level validation failures that caused this exception.</param>
    public ValidationException(IReadOnlyList<ValidationFailure> failures)
        : base("One or more validation failures have occurred.")
    {
        Failures = failures;
        FailuresByProperty = failures
            .GroupBy(f => f.PropertyName)
            .ToDictionary(
                g => g.Key,
                g => g.Select(f => f.ErrorMessage).ToArray() as IReadOnlyList<string>);
    }

    /// <summary>
    /// Gets the complete collection of validation failures that caused this exception.
    /// Each failure contains the property name, error message, attempted value, error code,
    /// and severity level, providing comprehensive context for error handling.
    /// </summary>
    public IReadOnlyList<ValidationFailure> Failures { get; }

    /// <summary>
    /// Gets the validation failures grouped by property name for convenient access.
    /// Keys are property names; values are the error messages for that property.
    ///
    /// This dictionary format is directly compatible with ASP.NET Core's
    /// <c>ValidationProblemDetails</c> and can be returned as-is in API error responses.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FailuresByProperty { get; }
}
