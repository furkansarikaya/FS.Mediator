using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Exceptions;
using FS.Mediator.Features.Validation.Models;
using FS.Mediator.Features.Validation.Models.Enums;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.Validation.Behaviors;

/// <summary>
/// Pipeline behavior that validates requests before they reach their handlers.
///
/// Imagine a bouncer at an exclusive nightclub. Before anyone enters (before the handler
/// processes the request), the bouncer checks everyone against the rules:
/// 1. Do they meet the dress code? (required fields, format validation)
/// 2. Are they on the guest list? (authorization, business rule compliance)
/// 3. Are they behaving appropriately? (data consistency, range checks)
///
/// If someone fails the checks with a serious violation (Error severity), they're turned
/// away entirely and given a detailed explanation of why. Minor issues (Warnings) get
/// a note in the logbook, and trivial observations (Info) are quietly recorded for the
/// record but don't delay entry.
///
/// This behavior executes all registered <see cref="IValidator{TRequest}"/> implementations
/// for the incoming request type in parallel for maximum performance. The behavior
/// has zero overhead when no validators are registered - it simply passes through to
/// the next handler in the pipeline.
///
/// Severity-based handling:
/// - <see cref="ValidationSeverity.Error"/>: Throws <see cref="ValidationException"/> with all error details
/// - <see cref="ValidationSeverity.Warning"/>: Logged at Warning level, request continues
/// - <see cref="ValidationSeverity.Info"/>: Logged at Debug level, request continues
///
/// This is typically one of the first behaviors in the pipeline, ensuring that
/// invalid requests are rejected before any business logic, database calls, or
/// external service interactions occur.
/// </summary>
/// <typeparam name="TRequest">The type of request being validated.</typeparam>
/// <typeparam name="TResponse">The type of response returned by the request.</typeparam>
public class ValidationBehavior<TRequest, TResponse>(
    IEnumerable<IValidator<TRequest>> validators,
    ILogger<ValidationBehavior<TRequest, TResponse>> logger) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IEnumerable<IValidator<TRequest>> _validators = validators ?? throw new ArgumentNullException(nameof(validators));
    private readonly ILogger<ValidationBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var validatorList = _validators.ToList();

        if (validatorList.Count == 0)
        {
            return await next(cancellationToken);
        }

        _logger.LogDebug("Validating request {RequestName} with {ValidatorCount} validator(s)", requestName, validatorList.Count);

        var validationTasks = validatorList.Select(v => v.ValidateAsync(request, cancellationToken));
        var validationResults = await Task.WhenAll(validationTasks);

        var failures = validationResults
            .SelectMany(result => result)
            .ToList();

        if (failures.Count == 0)
        {
            return await next(cancellationToken);
        }

        // Process non-error severity failures (log them but don't block)
        ProcessNonErrorFailures(failures, requestName);

        // Check for error-level failures
        var errors = failures
            .Where(f => f.Severity == ValidationSeverity.Error)
            .ToList();

        if (errors.Count > 0)
        {
            _logger.LogWarning("Validation failed for {RequestName} with {ErrorCount} error(s)", requestName, errors.Count);
            throw new ValidationException(errors);
        }

        return await next(cancellationToken);
    }

    /// <summary>
    /// Logs warning and info-level validation failures without blocking the request.
    /// Warnings are logged at Warning level for operational monitoring, while info-level
    /// messages are logged at Debug level for development diagnostics.
    /// </summary>
    private void ProcessNonErrorFailures(List<ValidationFailure> failures, string requestName)
    {
        var warnings = failures.Where(f => f.Severity == ValidationSeverity.Warning).ToList();
        foreach (var warning in warnings)
        {
            _logger.LogWarning("Validation warning for {RequestName}.{PropertyName}: {ErrorMessage}",
                requestName, warning.PropertyName, warning.ErrorMessage);
        }

        var infos = failures.Where(f => f.Severity == ValidationSeverity.Info).ToList();
        foreach (var info in infos)
        {
            _logger.LogDebug("Validation info for {RequestName}.{PropertyName}: {ErrorMessage}",
                requestName, info.PropertyName, info.ErrorMessage);
        }
    }
}
