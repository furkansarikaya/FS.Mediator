# Example: Web API

A minimal ASP.NET Core API that uses FS.Mediator for requests, validation, resilience, a streamed endpoint and a
readiness probe. The whole application is one file; it compiles and runs as shown against FS.Mediator 11.x.

```bash
dotnet new web -n UsersApi
cd UsersApi
dotnet add package FS.Mediator
# replace Program.cs with the code below
dotnet run
```

## Program.cs

```csharp
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using FS.Mediator.Extensions;
using FS.Mediator.Features.CircuitBreaker.Exceptions;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;
using FS.Mediator.Features.HealthReporting.Core;
using FS.Mediator.Features.HealthReporting.Models;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Models.Enums;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Exceptions;
using FS.Mediator.Features.Validation.Models;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<UserStore>();
builder.Services.AddProblemDetails();

builder.Services
    .AddFSMediator(typeof(Program).Assembly)
    .AddLoggingBehavior()
    .AddValidationBehavior()
    .AddCircuitBreakerBehavior(CircuitBreakerPreset.Balanced)
    .AddRetryBehavior(RetryPreset.Conservative)
    .AddTimeoutBehavior(TimeoutPreset.Standard);

builder.Services.AddHealthChecks().AddCheck<MediatorHealthCheck>("mediator", tags: ["ready"]);

var app = builder.Build();

// Translate the mediator's exceptions into RFC 7807 responses in one place.
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var result = exception switch
    {
        ValidationException v => Results.ValidationProblem(
            v.FailuresByProperty.ToDictionary(p => p.Key, p => p.Value.ToArray())),
        MediatorTimeoutException => Results.Problem(statusCode: 504, title: "The operation timed out."),
        CircuitBreakerOpenException => Results.Problem(statusCode: 503, title: "A dependency is unavailable."),
        _ => Results.Problem(statusCode: 500)
    };
    await result.ExecuteAsync(context);
}));

app.MapGet("/users/{id:int}", async (int id, IMediator mediator, CancellationToken ct) =>
    await mediator.SendAsync(new GetUser(id), ct) is { } user ? Results.Ok(user) : Results.NotFound());

app.MapPost("/users", async (CreateUser command, IMediator mediator, CancellationToken ct) =>
{
    var user = await mediator.SendAsync(command, ct);
    return Results.Created($"/users/{user.Id}", user);
});

// IAsyncEnumerable is written to the response as it is produced.
app.MapGet("/users", (IMediator mediator, CancellationToken ct) => mediator.CreateStream(new ListUsers(), ct));

app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

app.Run();

// --- messages and handlers ---

public record User(int Id, string Name, string Email);

public record GetUser(int Id) : IRequest<User?>;
public record CreateUser(string Name, string Email) : IRequest<User>;
public record ListUsers : IStreamRequest<User>;

public class UserStore
{
    private readonly ConcurrentDictionary<int, User> _users = new();
    private int _nextId;

    public User? Find(int id) => _users.GetValueOrDefault(id);
    public User Add(string name, string email)
    {
        var user = new User(Interlocked.Increment(ref _nextId), name, email);
        _users[user.Id] = user;
        return user;
    }
    public IEnumerable<User> All() => _users.Values.OrderBy(u => u.Id);
}

public class GetUserHandler(UserStore store) : IRequestHandler<GetUser, User?>
{
    public Task<User?> HandleAsync(GetUser request, CancellationToken cancellationToken = default)
        => Task.FromResult(store.Find(request.Id));
}

public class CreateUserHandler(UserStore store) : IRequestHandler<CreateUser, User>
{
    public Task<User> HandleAsync(CreateUser request, CancellationToken cancellationToken = default)
        => Task.FromResult(store.Add(request.Name, request.Email));
}

public class ListUsersHandler(UserStore store) : IStreamRequestHandler<ListUsers, User>
{
    public async IAsyncEnumerable<User> HandleAsync(ListUsers request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var user in store.All())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return user;
            await Task.Yield();
        }
    }
}

public class CreateUserValidator : IValidator<CreateUser>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(CreateUser request, CancellationToken cancellationToken = default)
    {
        var failures = new List<ValidationFailure>();
        if (string.IsNullOrWhiteSpace(request.Name))
            failures.Add(new ValidationFailure { PropertyName = nameof(request.Name), ErrorMessage = "Name is required." });
        if (!request.Email.Contains('@'))
            failures.Add(new ValidationFailure { PropertyName = nameof(request.Email), ErrorMessage = "Email is not valid." });
        return Task.FromResult<IEnumerable<ValidationFailure>>(failures);
    }
}

// --- readiness probe backed by the circuit breaker report ---

public sealed class MediatorHealthCheck(IMediatorHealthReporter reporter) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var report = reporter.GetReport();
        var data = report.Circuits.ToDictionary(c => $"{c.Kind}:{c.RequestType.Name}", c => (object)c.State.ToString());
        return Task.FromResult(report.Status switch
        {
            MediatorHealthStatus.Healthy => HealthCheckResult.Healthy(data: data),
            MediatorHealthStatus.Degraded => HealthCheckResult.Degraded(data: data),
            _ => new HealthCheckResult(context.Registration.FailureStatus, data: data)
        });
    }
}
```

## What to notice

- **Registration order is pipeline order.** Logging is outermost, validation runs before the circuit breaker and
  retry, and the timeout is innermost so every retry attempt gets its own 30 seconds. See
  [Behaviors: ordering](../../configuration/behaviors.md#ordering).
- **Validation is separate from the endpoint.** `CreateUserValidator` is found by the assembly scan and executed by
  `AddValidationBehavior()`. The endpoint has no validation code; the exception handler turns
  `ValidationException.FailuresByProperty` into a standard validation problem response:

  ```json
  {
    "title": "One or more validation errors occurred.",
    "status": 400,
    "errors": { "Name": ["Name is required."], "Email": ["Email is not valid."] }
  }
  ```

- **Timeouts and open circuits map to 504 and 503** in the same handler.
- **`GET /users` streams.** The endpoint returns the `IAsyncEnumerable<User>` from `CreateStream`; ASP.NET Core
  serializes items as the handler yields them, and a client that disconnects cancels the handler through the request's
  `CancellationToken`.
- **`/health/ready`** reports the circuit breaker state through `IMediatorHealthReporter`
  ([Health reporting](../../monitoring/health-checks.md)).

## Before copying this to production

- The retry behavior applies to every request, including `CreateUser`. With the default predicate only transient
  exception types are retried, but a command that is not idempotent should not be retried blindly. Either narrow
  `ShouldRetryPredicate` or apply retry through a
  [behavior constrained to safe requests](../../configuration/custom-behaviors.md#limiting-a-behavior-to-some-requests).
- `UserStore` is an in-memory stand-in for your data access.
