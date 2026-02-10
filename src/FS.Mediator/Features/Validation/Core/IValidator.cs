using FS.Mediator.Features.Validation.Models;

namespace FS.Mediator.Features.Validation.Core;

/// <summary>
/// Defines a validator for a specific request type.
///
/// Think of validators as quality inspectors on an assembly line. Each inspector
/// specializes in checking specific aspects of the product (request):
/// - One inspector checks dimensions (required fields, length constraints)
/// - Another checks materials (data types, format compliance)
/// - A third checks safety standards (business rules, authorization)
///
/// Multiple validators can be registered for the same request type, and all will be
/// executed in parallel during validation. This enables a clean separation of validation
/// concerns - you can have one validator for structural rules, another for business rules,
/// and a third for cross-cutting security checks.
///
/// Key design decisions:
/// - This is the library's own interface, intentionally lightweight and zero-dependency
///   (no FluentValidation or other external validation library required)
/// - Returns <see cref="IEnumerable{ValidationFailure}"/> rather than throwing exceptions,
///   allowing multiple failures to be collected and reported at once
/// - An empty result indicates the request is valid - no special "success" type needed
/// - Supports async validation for rules that need I/O (e.g., checking uniqueness against a database)
///
/// Registration: Validators are auto-discovered during assembly scanning in
/// <c>AddFSMediator()</c> and registered as Scoped services. You can also register
/// them manually for fine-grained control over lifetime and configuration.
/// </summary>
/// <typeparam name="TRequest">The type of request to validate.</typeparam>
public interface IValidator<in TRequest>
{
    /// <summary>
    /// Validates the specified request and returns any validation failures found.
    ///
    /// Return an empty collection to indicate the request is valid.
    /// Each <see cref="ValidationFailure"/> in the result should include at minimum
    /// the <see cref="ValidationFailure.PropertyName"/> and <see cref="ValidationFailure.ErrorMessage"/>.
    /// Set <see cref="ValidationFailure.Severity"/> to control whether the failure blocks
    /// processing or is treated as a warning/info message.
    /// </summary>
    /// <param name="request">The request instance to validate.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the validation operation.</param>
    /// <returns>
    /// A collection of validation failures. An empty collection means the request passed validation.
    /// </returns>
    Task<IEnumerable<ValidationFailure>> ValidateAsync(TRequest request, CancellationToken cancellationToken = default);
}
