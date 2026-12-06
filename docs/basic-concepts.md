# Core concepts

FS.Mediator has three kinds of messages. All of them are sent through `IMediator`
(`FS.Mediator.Features.RequestHandling.Core`).

| Message | Interface | Handler | Sent with | Handlers |
|---|---|---|---|---|
| Request with a response | `IRequest<TResponse>` | `IRequestHandler<TRequest, TResponse>` | `SendAsync` | exactly one |
| Request without a response | `IRequest` | `IRequestHandler<TRequest>` | `SendAsync` | exactly one |
| Notification | `INotification` | `INotificationHandler<TNotification>` | `PublishAsync` | zero or more |
| Stream | `IStreamRequest<TResponse>` | `IStreamRequestHandler<TRequest, TResponse>` | `CreateStream` | exactly one |

## Requests

```csharp
public record GetUser(int Id) : IRequest<User>;

public class GetUserHandler : IRequestHandler<GetUser, User>
{
    public Task<User> HandleAsync(GetUser request, CancellationToken cancellationToken = default)
        => Task.FromResult(new User(request.Id, "Ada", "ada@example.com"));
}

User user = await mediator.SendAsync(new GetUser(42), ct);
```

`SendAsync` with a request that has no registered handler throws `HandlerNotFoundException`. It is thrown before any
interceptor or behavior runs.

## Requests without a response

`IRequest` derives from `IRequest<Unit>`. Implement `IRequestHandler<TRequest>` and return a plain `Task`:

```csharp
public record DeactivateUser(int Id) : IRequest;

public class DeactivateUserHandler : IRequestHandler<DeactivateUser>
{
    public Task HandleAsync(DeactivateUser request, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

await mediator.SendAsync(new DeactivateUser(42), ct);
```

A void request runs through the same pipeline as any other request, with `Unit` as the response type: behaviors,
processors and interceptors see it as `<DeactivateUser, Unit>`. The older form, `IRequest<Unit>` with
`IRequestHandler<TRequest, Unit>` returning `Unit.Value`, keeps working.

## Notifications

```csharp
public record UserDeactivated(int Id) : INotification;

public class SendGoodbyeEmail : INotificationHandler<UserDeactivated>
{
    public Task HandleAsync(UserDeactivated notification, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

await mediator.PublishAsync(new UserDeactivated(42), ct);
```

A notification with no handlers completes without doing anything. Handlers run concurrently by default; see
[Notifications](configuration/notifications.md) for the other strategies. Pipeline behaviors and interceptors do not
apply to notifications.

## Streams

```csharp
public record ExportUsers(string Country) : IStreamRequest<User>;

public class ExportUsersHandler : IStreamRequestHandler<ExportUsers, User>
{
    public async IAsyncEnumerable<User> HandleAsync(ExportUsers request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < 3; i++)
        {
            await Task.Yield();
            yield return new User(i, $"user-{i}", $"user-{i}@example.com");
        }
    }
}

await foreach (var user in mediator.CreateStream(new ExportUsers("TR"), ct))
    Console.WriteLine(user.Name);
```

See [Streaming](streaming/overview.md).

## The request pipeline

`SendAsync` runs these steps in order:

1. Resolve the handler (`HandlerNotFoundException` if there is none).
2. Typed request interceptors (`IRequestInterceptor<TRequest, TResponse>`), then global request interceptors.
3. Pipeline behaviors (`IPipelineBehavior<TRequest, TResponse>`), outermost first.
4. The handler.
5. Typed response interceptors, then global response interceptors.

```mermaid
flowchart LR
    S[SendAsync] --> RI[Request interceptors]
    RI --> B1[Behavior 1]
    B1 --> B2[Behavior 2]
    B2 --> H[Handler]
    H --> B2
    B2 --> B1
    B1 --> PI[Response interceptors]
    PI --> R[Response]
```

**Behavior order is registration order: the first behavior registered is the outermost.** It runs first on the way
in and last on the way out. See [Behaviors](configuration/behaviors.md#ordering).

`CreateStream` resolves the handler and wraps it with the registered `IStreamPipelineBehavior<TRequest, TResponse>`
instances in the same way. Interceptors are not part of the stream pipeline.

## What `AddFSMediator` registers

```csharp
services.AddFSMediator(typeof(Program).Assembly, typeof(SomeHandlerInAnotherAssembly).Assembly);
```

- `IMediator`, scoped.
- `INotificationPublisher`, singleton: the parallel publisher unless you registered another one.
- `IMediatorHealthReporter`, singleton.
- From the scanned assemblies, as **scoped** services: every non-abstract, non-generic class that implements
  `IRequestHandler<,>`, `IRequestHandler<>`, `IStreamRequestHandler<,>`, `INotificationHandler<>`, `IValidator<>`,
  `IExceptionHandler<,,>`, `IRequestPreProcessor<>`, `IRequestPostProcessor<,>`, `IRequestInterceptor<,>`,
  `IResponseInterceptor<,>`, `IGlobalRequestInterceptor` or `IGlobalResponseInterceptor`.

Open generic classes are skipped by the scan; register them yourself. Calling `AddFSMediator` twice does not register
anything twice. With no assemblies it scans the assembly that called it.

`AddFSMediator` does **not** add any behavior. Validators, exception handlers and processors are found by the scan, but
they only run once the matching behavior is registered (`AddValidationBehavior`, `AddExceptionHandlingBehavior`,
`AddRequestPreProcessorBehavior`, `AddRequestPostProcessorBehavior`). Interceptors run without any further
registration.

Because `IMediator` and the handlers are scoped, resolve `IMediator` from a scope (a web request, or
`provider.CreateScope()`).

## How dispatch works

The first call for a request type builds a typed dispatcher for it and caches it; later calls use the cached
dispatcher and involve no reflection. This is where the measured ~130 ns per `SendAsync` comes from
([details](monitoring/metrics.md#cost)).

## Next steps

- [Behaviors](configuration/behaviors.md)
- [Core interfaces reference](api-reference/core-interfaces.md)
