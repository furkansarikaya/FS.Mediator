# Pre/Post Processor Guide

## Overview

```mermaid
flowchart TD
    A[Request] --> B[Pre-Processors]
    B --> C[Pipeline Behaviors]
    C --> D[Handler]
    D --> E[Post-Processors]
    E --> F[Response]
```

Pre-processors and post-processors are lightweight hooks that run immediately before and after your handler, respectively. Unlike pipeline behaviors, they do not wrap the handler -- they execute in sequence without access to the `next` delegate, making them simpler to implement and easier to reason about.

## IRequestPreProcessor&lt;TRequest&gt;

```csharp
public interface IRequestPreProcessor<in TRequest>
    where TRequest : notnull
{
    Task ProcessAsync(TRequest request, CancellationToken ct);
}
```

Pre-processors receive the request before the handler executes. They can inspect, enrich, or reject the request but cannot modify the response.

### Example: Authorization Check

```csharp
public class AuthorizationPreProcessor<TRequest> : IRequestPreProcessor<TRequest>
    where TRequest : notnull
{
    private readonly ICurrentUserService _currentUser;
    private readonly IAuthorizationService _authorization;

    public AuthorizationPreProcessor(
        ICurrentUserService currentUser,
        IAuthorizationService authorization)
    {
        _currentUser = currentUser;
        _authorization = authorization;
    }

    public async Task ProcessAsync(TRequest request, CancellationToken ct)
    {
        var user = _currentUser.User
            ?? throw new UnauthorizedAccessException("No authenticated user.");

        var authorized = await _authorization.AuthorizeAsync(user, request, "DefaultPolicy");
        if (!authorized.Succeeded)
        {
            throw new ForbiddenAccessException(typeof(TRequest).Name);
        }
    }
}
```

### Example: Request Enrichment

```csharp
public class TimestampPreProcessor<TRequest> : IRequestPreProcessor<TRequest>
    where TRequest : notnull
{
    public Task ProcessAsync(TRequest request, CancellationToken ct)
    {
        if (request is ITimestamped timestamped)
        {
            timestamped.RequestedAt = DateTimeOffset.UtcNow;
        }

        return Task.CompletedTask;
    }
}
```

## IRequestPostProcessor&lt;TRequest, TResponse&gt;

```csharp
public interface IRequestPostProcessor<in TRequest, in TResponse>
    where TRequest : notnull
{
    Task ProcessAsync(TRequest request, TResponse response, CancellationToken ct);
}
```

Post-processors receive both the request and the response after the handler has completed successfully. They are ideal for side-effects that should not alter the response.

### Example: Audit Logging

```csharp
public class AuditPostProcessor<TRequest, TResponse>
    : IRequestPostProcessor<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly IAuditLog _auditLog;
    private readonly ICurrentUserService _currentUser;

    public AuditPostProcessor(IAuditLog auditLog, ICurrentUserService currentUser)
    {
        _auditLog = auditLog;
        _currentUser = currentUser;
    }

    public async Task ProcessAsync(
        TRequest request, TResponse response, CancellationToken ct)
    {
        await _auditLog.RecordAsync(new AuditEntry
        {
            UserId = _currentUser.UserId,
            Action = typeof(TRequest).Name,
            Timestamp = DateTimeOffset.UtcNow,
            Success = true
        }, ct);
    }
}
```

### Example: Response Caching

```csharp
public class CachingPostProcessor<TRequest, TResponse>
    : IRequestPostProcessor<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly IDistributedCache _cache;

    public CachingPostProcessor(IDistributedCache cache)
    {
        _cache = cache;
    }

    public async Task ProcessAsync(
        TRequest request, TResponse response, CancellationToken ct)
    {
        if (request is ICacheable cacheable)
        {
            var key = cacheable.CacheKey;
            var json = JsonSerializer.Serialize(response);
            await _cache.SetStringAsync(key, json, new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = cacheable.CacheDuration
            }, ct);
        }
    }
}
```

## Common Use Cases

```mermaid
flowchart LR
    subgraph Pre-Processors
        A[Authorization]
        B[Enrichment]
        C[Logging Start]
    end
    subgraph Post-Processors
        D[Audit Trail]
        E[Caching]
        F[Notifications]
    end
```

| Category | Pre-Processor | Post-Processor |
|----------|---------------|----------------|
| Security | Authorization, authentication checks | Audit logging |
| Data | Request enrichment, default values | Response caching |
| Observability | Log request start, set correlation ID | Log completion, record metrics |
| Integration | -- | Send notifications, publish events |

## Registration

### Auto-Scan Registration

```csharp
builder.Services.AddFSMediator(typeof(Program).Assembly);
```

All classes implementing `IRequestPreProcessor<T>` or `IRequestPostProcessor<T, T>` in the scanned assemblies are registered automatically with `Scoped` lifetime.

### Manual Registration

```csharp
builder.Services.AddScoped(typeof(IRequestPreProcessor<>), typeof(AuthorizationPreProcessor<>));
builder.Services.AddScoped(typeof(IRequestPostProcessor<,>), typeof(AuditPostProcessor<,>));
```

### Ordering Multiple Processors

When multiple pre-processors or post-processors are registered for the same request type, they execute in registration order:

```csharp
// Pre-processors run in this order:
builder.Services.AddScoped(typeof(IRequestPreProcessor<>), typeof(AuthorizationPreProcessor<>));  // 1st
builder.Services.AddScoped(typeof(IRequestPreProcessor<>), typeof(TimestampPreProcessor<>));       // 2nd

// Post-processors run in this order:
builder.Services.AddScoped(typeof(IRequestPostProcessor<,>), typeof(AuditPostProcessor<,>));       // 1st
builder.Services.AddScoped(typeof(IRequestPostProcessor<,>), typeof(CachingPostProcessor<,>));     // 2nd
```

## Post-Processor Exception Isolation

Post-processors run after the handler has successfully produced a response. If a post-processor throws an exception, the behavior depends on configuration:

```mermaid
flowchart TD
    A[Handler completes] --> B[Post-Processor 1]
    B --> C[Post-Processor 2]
    C -->|Exception| D{IsolatePostProcessorExceptions?}
    D -->|true| E[Log and continue -- response is returned]
    D -->|false| F[Exception propagates to caller]
```

```csharp
builder.Services
    .AddFSMediator()
    .AddProcessorBehavior(options =>
    {
        options.IsolatePostProcessorExceptions = true;  // Default: false
    });
```

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| `IsolatePostProcessorExceptions` | `bool` | `false` | When `true`, post-processor failures are logged but do not prevent the response from being returned. Useful when post-processors perform non-critical side-effects like analytics or caching. |

### When to Enable Isolation

Enable isolation when your post-processors perform non-critical work:

```csharp
// Safe to isolate: cache write failure should not fail the request
public class CachingPostProcessor<TRequest, TResponse> : IRequestPostProcessor<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task ProcessAsync(TRequest request, TResponse response, CancellationToken ct)
    {
        // If Redis is down, the response is already computed -- no need to fail
        await _cache.SetAsync(GetKey(request), response, ct);
    }
}
```

Do **not** enable isolation when post-processors perform critical work that the caller depends on (for example, publishing a domain event that triggers a downstream process).

## Related Documentation
- [Core Interfaces](../api-reference/core-interfaces.md)
- [Validation Guide](validation.md)
- [Behavior Configuration](behaviors.md)
- [Custom Behaviors](custom-behaviors.md)
