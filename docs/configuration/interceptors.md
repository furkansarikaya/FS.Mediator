# Interceptors

Interceptors transform a request before it enters the pipeline and a response after it left it. Unlike behaviors they
do not wrap the handler: a request interceptor returns the request to continue with, a response interceptor returns
the response to hand to the caller.

Order inside `SendAsync`:

1. Typed request interceptors, in registration order
2. Global request interceptors, in registration order
3. Behaviors and the handler
4. Typed response interceptors, in registration order
5. Global response interceptors, in registration order

Interceptors apply to `SendAsync` only; streams and notifications have none.

## Typed interceptors

Typed interceptors are bound to one request/response pair.

```csharp
using FS.Mediator.Features.RequestHandling.Interceptors;

public class TrimUserQueryInterceptor : IRequestInterceptor<GetUser, User>
{
    public Task<GetUser> InterceptRequestAsync(GetUser request, CancellationToken cancellationToken = default)
        => Task.FromResult(request with { Id = Math.Abs(request.Id) });
}

public class MaskEmailInterceptor : IResponseInterceptor<GetUser, User>
{
    public Task<User> InterceptResponseAsync(GetUser request, User response, CancellationToken cancellationToken = default)
        => Task.FromResult(response with { Email = "***" });
}
```

Behaviors and the handler receive the request returned by the last request interceptor.

## Global interceptors

Global interceptors see every request as `object`.

```csharp
public class AuditRequestInterceptor(ILogger<AuditRequestInterceptor> logger) : IGlobalRequestInterceptor
{
    public Task<object> InterceptRequestAsync(object request, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Request {Type}", request.GetType().Name);
        return Task.FromResult(request);
    }

    // Optional. The default implementation returns true for every request type.
    public bool ShouldIntercept(Type requestType) => requestType.Namespace?.StartsWith("Billing") != true;
}

public class AuditResponseInterceptor : IGlobalResponseInterceptor
{
    public Task<object?> InterceptResponseAsync(object request, object? response, CancellationToken cancellationToken = default)
        => Task.FromResult(response);

    // Optional: bool ShouldIntercept(Type requestType, Type responseType) => true;
}
```

A global interceptor must return an object of the same request (or response) type it received; the mediator casts
the result back, so returning a different type throws `InvalidCastException`.

## Registration

Interceptor classes in the assemblies passed to `AddFSMediator` are registered automatically (scoped). Nothing else
is needed, and there is no "interceptor behavior" to add.

For interceptors that live elsewhere, need another lifetime, or need a factory, register them explicitly:

```csharp
services.AddRequestInterceptor<GetUser, User, TrimUserQueryInterceptor>();
services.AddResponseInterceptor<GetUser, User, MaskEmailInterceptor>(ServiceLifetime.Singleton);
services.AddRequestInterceptor<GetUser, User, TrimUserQueryInterceptor>(sp => new TrimUserQueryInterceptor());
services.AddGlobalRequestInterceptor<AuditRequestInterceptor>();
services.AddGlobalResponseInterceptor<AuditResponseInterceptor>();
```

All of these default to `ServiceLifetime.Scoped`. `AddRequestInterceptor` and `AddResponseInterceptor` have an
overload taking a `Func<IServiceProvider, TInterceptor>` factory.

> **Do not register the same interceptor both ways.** The explicit methods always add a registration, so an
> interceptor that was already found by the `AddFSMediator` scan and is then added explicitly runs twice.

## Interceptor or behavior?

| Need | Use |
|---|---|
| Change the request or the response | Interceptor |
| Run code around the handler (timing, try/catch, retry, short-circuit) | [Behavior](custom-behaviors.md) |
| React to one request type before/after its handler | [Processor](processors.md) |

Exceptions thrown by a request interceptor happen before the behaviors start, and exceptions thrown by a response
interceptor happen after they finished; neither is seen by the exception handling, retry or logging behaviors.
