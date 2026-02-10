using System.Runtime.CompilerServices;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Exceptions;
using FS.Mediator.Features.Validation.Models;
using FS.Mediator.Features.Validation.Models.Enums;
using Microsoft.Extensions.Logging;

namespace FS.Mediator.Features.Validation.Behaviors.Streaming;

/// <summary>
/// Streaming pipeline behavior that validates streaming requests before the stream starts producing data.
///
/// Think of this as a pre-flight check before an airplane takes off. Before the engines
/// start (before the stream begins yielding items), the pilot runs through a checklist:
/// 1. Are the instruments calibrated? (request parameters valid)
/// 2. Is the fuel level adequate? (required fields present)
/// 3. Is the weather acceptable? (business rules satisfied)
///
/// If any critical check fails, the flight is cancelled before takeoff - not mid-air.
/// This is fundamentally different from regular stream behaviors that monitor during
/// flight. Validation happens once, upfront, before any data flows.
///
/// Key design decision: Unlike other streaming behaviors that use the Channel-based
/// pattern for error handling during enumeration, this behavior does NOT need a Channel
/// because validation is a pure pre-check. The request is validated synchronously before
/// the stream begins, making the implementation simpler and more efficient.
///
/// This ensures that:
/// - Invalid requests never start streaming (saving resources)
/// - Validation errors are reported immediately (better user experience)
/// - No partial streams are produced for invalid requests (data consistency)
/// - The validation overhead is one-time only, not per-item
/// </summary>
/// <typeparam name="TRequest">The type of streaming request being validated.</typeparam>
/// <typeparam name="TResponse">The type of each item in the stream.</typeparam>
public class StreamingValidationBehavior<TRequest, TResponse>(
    IEnumerable<IValidator<TRequest>> validators,
    ILogger<StreamingValidationBehavior<TRequest, TResponse>> logger) : IStreamPipelineBehavior<TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    private readonly IEnumerable<IValidator<TRequest>> _validators = validators ?? throw new ArgumentNullException(nameof(validators));
    private readonly ILogger<StreamingValidationBehavior<TRequest, TResponse>> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <inheritdoc />
    public async IAsyncEnumerable<TResponse> HandleAsync(
        TRequest request,
        StreamRequestHandlerDelegate<TResponse> next,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var requestName = typeof(TRequest).Name;
        var validatorList = _validators.ToList();

        if (validatorList.Count > 0)
        {
            _logger.LogDebug("Validating streaming request {RequestName} with {ValidatorCount} validator(s)", requestName, validatorList.Count);

            var validationTasks = validatorList.Select(v => v.ValidateAsync(request, cancellationToken));
            var validationResults = await Task.WhenAll(validationTasks);

            var failures = validationResults
                .SelectMany(result => result)
                .ToList();

            if (failures.Count > 0)
            {
                // Log warnings and info-level failures
                foreach (var warning in failures.Where(f => f.Severity == ValidationSeverity.Warning))
                {
                    _logger.LogWarning("Validation warning for {RequestName}.{PropertyName}: {ErrorMessage}",
                        requestName, warning.PropertyName, warning.ErrorMessage);
                }

                foreach (var info in failures.Where(f => f.Severity == ValidationSeverity.Info))
                {
                    _logger.LogDebug("Validation info for {RequestName}.{PropertyName}: {ErrorMessage}",
                        requestName, info.PropertyName, info.ErrorMessage);
                }

                var errors = failures.Where(f => f.Severity == ValidationSeverity.Error).ToList();
                if (errors.Count > 0)
                {
                    _logger.LogWarning("Streaming validation failed for {RequestName} with {ErrorCount} error(s)", requestName, errors.Count);
                    throw new ValidationException(errors);
                }
            }
        }

        // Validation passed; yield all items from the inner stream
        await foreach (var item in next(cancellationToken).WithCancellation(cancellationToken))
        {
            yield return item;
        }
    }
}
