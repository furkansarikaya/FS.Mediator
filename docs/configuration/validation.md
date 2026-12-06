# Validation

Validators check a request before it reaches its handler. FS.Mediator defines its own small `IValidator<T>`
interface; it does not depend on FluentValidation or any other library (you can call one from inside a validator).

## Write a validator

```csharp
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Models;
using FS.Mediator.Features.Validation.Models.Enums;

public class GetUserValidator : IValidator<GetUser>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(GetUser request, CancellationToken cancellationToken = default)
    {
        var failures = new List<ValidationFailure>();
        if (request.Id <= 0)
            failures.Add(new ValidationFailure
            {
                PropertyName = nameof(request.Id),
                ErrorMessage = "Id must be positive.",
                ErrorCode = "USER_ID_RANGE",
                AttemptedValue = request.Id,
                Severity = ValidationSeverity.Error
            });
        return Task.FromResult<IEnumerable<ValidationFailure>>(failures);
    }
}
```

Return an empty sequence when the request is valid.

## Register

```csharp
services
    .AddFSMediator(typeof(Program).Assembly)   // finds every IValidator<T> in the assembly (scoped)
    .AddValidationBehavior();                  // runs them
```

Both calls are needed: the scan registers validators, the behavior executes them. Validators are resolved from the
container, so they can take dependencies.

## What the behavior does

1. Resolves every `IValidator<TRequest>` for the request. With none registered the request passes straight through.
2. Runs all of them concurrently and collects every failure.
3. Logs `Warning` failures at warning level and `Info` failures at debug level.
4. If at least one failure has severity `Error`, throws `ValidationException` and the handler does not run.
   Otherwise the request continues.

### Severities

| `ValidationSeverity` | Effect |
|---|---|
| `Error` (default) | Blocks the request: `ValidationException` |
| `Warning` | Logged at warning level, request continues |
| `Info` | Logged at debug level, request continues |

### ValidationFailure

| Property | Type | Default |
|---|---|---|
| `PropertyName` | `string` | `""` |
| `ErrorMessage` | `string` | `""` |
| `AttemptedValue` | `object?` | `null` |
| `ErrorCode` | `string?` | `null` |
| `Severity` | `ValidationSeverity` | `Error` |

## Handling ValidationException

```csharp
using FS.Mediator.Features.Validation.Exceptions;

try
{
    await mediator.SendAsync(new GetUser(-1), ct);
}
catch (ValidationException ex)
{
    foreach (var failure in ex.Failures)                       // error-level failures only
        Console.WriteLine($"{failure.PropertyName}: {failure.ErrorMessage} ({failure.ErrorCode})");

    IReadOnlyDictionary<string, IReadOnlyList<string>> byProperty = ex.FailuresByProperty;
}
```

`Failures` holds the error-level failures; warnings and infos are not included. `FailuresByProperty` groups the
messages by property name, which maps directly onto an RFC 7807 validation problem response
(see the [Web API example](../examples/web-api/README.md)).

## Streaming

`AddStreamingValidationBehavior()` does the same for stream requests. Validation runs once, when enumeration starts
(the first `MoveNextAsync`), not per item; a failing request throws `ValidationException` before the handler produces
anything.

```csharp
services.AddStreamingValidationBehavior();

public class ExportUsersValidator : IValidator<ExportUsers>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(ExportUsers request, CancellationToken cancellationToken = default)
    {
        IEnumerable<ValidationFailure> failures = request.Country.Length == 2
            ? []
            : [new ValidationFailure { PropertyName = nameof(request.Country), ErrorMessage = "Use a two-letter country code." }];
        return Task.FromResult(failures);
    }
}
```

## Where to place it

Register validation before (outside) retry and circuit breaker so an invalid request is rejected once and is never
counted as a dependency failure. See [ordering](behaviors.md#ordering).
