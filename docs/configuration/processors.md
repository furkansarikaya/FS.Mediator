# Pre and post processors

Processors are small hooks that run right before and right after a handler without wrapping it. Use them for work
that belongs to one request type: normalizing input, an authorization check, writing a cache entry, an audit record.
When you need to wrap the handler (try/catch, timing, retry), write a [behavior](custom-behaviors.md) instead.

## Pre-processor

```csharp
using FS.Mediator.Features.Processing.Core;

public class RequireActiveTenant(ITenantContext tenant) : IRequestPreProcessor<GetUser>
{
    public Task ProcessAsync(GetUser request, CancellationToken cancellationToken = default)
    {
        if (!tenant.IsActive) throw new UnauthorizedAccessException("Tenant is suspended.");
        return Task.CompletedTask;
    }
}
```

## Post-processor

```csharp
public class CacheUser(IUserCache cache) : IRequestPostProcessor<GetUser, User>
{
    public Task ProcessAsync(GetUser request, User response, CancellationToken cancellationToken = default)
        => cache.SetAsync(request.Id, response, cancellationToken);
}
```

(`ITenantContext` and `IUserCache` stand for your own services.)

## Register

```csharp
services
    .AddFSMediator(typeof(Program).Assembly)   // finds the processors (scoped)
    .AddRequestPreProcessorBehavior()          // runs IRequestPreProcessor<TRequest>
    .AddRequestPostProcessorBehavior();        // runs IRequestPostProcessor<TRequest, TResponse>
```

The two behaviors are independent; register only the one you use. Like every behavior, their position in the
pipeline is their registration order.

## Semantics

| | Pre-processors | Post-processors |
|---|---|---|
| Run | before the rest of the pipeline, one after another, in registration order | after the inner pipeline returned successfully, one after another |
| A processor throws | the exception propagates; the handler does not run | the exception is **logged as an error and swallowed**; the remaining post-processors run and the handler's response is returned |
| Handler throws | — | post-processors do not run |
| Can change the response | — | no; it receives the response but the behavior returns the handler's original object |

Two consequences worth remembering:

- A post-processor cannot fail a request. Do not put anything there whose failure the caller must know about.
- A pre-processor can stop a request by throwing; that exception passes through any behavior registered outside the
  pre-processor behavior (for example exception handling).

Processors apply to `SendAsync` requests only, including void requests (`IRequestPostProcessor<TRequest, Unit>`).
There is no streaming variant.
