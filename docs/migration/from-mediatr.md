# Coming from MediatR

FS.Mediator uses the same shape as MediatR: requests, handlers, notifications, stream requests and pipeline
behaviors with matching interface names. Moving a codebase over is mostly a matter of changing `using` directives and
adding the `Async` suffix. This page lists the mapping and the differences that are not purely mechanical.

MediatR is a mature, widely used library. Since version 13 it is distributed under a commercial license by Lucky
Penny Software; check its license terms for what applies to you. FS.Mediator is MIT licensed. This page makes no
claims about MediatR beyond its public API names; verify the MediatR side against the version you use.

## API mapping

| MediatR | FS.Mediator | Notes |
|---|---|---|
| `IRequest<TResponse>` | `IRequest<TResponse>` | |
| `IRequest` | `IRequest` | Void request |
| `IRequestHandler<TRequest, TResponse>.Handle` | `IRequestHandler<TRequest, TResponse>.HandleAsync` | |
| `IRequestHandler<TRequest>.Handle` | `IRequestHandler<TRequest>.HandleAsync` | |
| `INotification`, `INotificationHandler<T>.Handle` | `INotification`, `INotificationHandler<T>.HandleAsync` | |
| `IStreamRequest<T>`, `IStreamRequestHandler<,>.Handle` | `IStreamRequest<T>`, `IStreamRequestHandler<,>.HandleAsync` | |
| `IMediator` / `ISender` / `IPublisher` | `IMediator` | One interface; there is no `ISender`/`IPublisher` split |
| `Send` | `SendAsync` | |
| `Publish` | `PublishAsync` | |
| `CreateStream` | `CreateStream` | |
| `IPipelineBehavior<,>.Handle` | `IPipelineBehavior<,>.HandleAsync` | `next` takes the cancellation token: `await next(cancellationToken)` |
| `IStreamPipelineBehavior<,>.Handle` | `IStreamPipelineBehavior<,>.HandleAsync` | |
| `IRequestPreProcessor<T>.Process` | `IRequestPreProcessor<T>.ProcessAsync` | Needs `AddRequestPreProcessorBehavior()` |
| `IRequestPostProcessor<,>.Process` | `IRequestPostProcessor<,>.ProcessAsync` | Needs `AddRequestPostProcessorBehavior()` |
| `INotificationPublisher` | `INotificationPublisher` | Different method signature; see [Notifications](../configuration/notifications.md#custom-publisher) |
| `Unit` | `Unit` | |
| `services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(asm))` | `services.AddFSMediator(asm)` | Assemblies are plain arguments; there is no configuration object |
| `cfg.AddOpenBehavior(typeof(B<,>))` | `services.AddPipelineBehavior(typeof(B<,>))` | |

Namespaces differ: FS.Mediator's types live under `FS.Mediator.Features.*` (see
[Core interfaces](../api-reference/core-interfaces.md)) and registration is in `FS.Mediator.Extensions`.

## Step by step

1. Replace the package:

   ```bash
   dotnet remove package MediatR
   dotnet add package FS.Mediator
   ```

2. Replace `using MediatR;` with the FS.Mediator namespaces. A `GlobalUsings.cs` keeps this in one place:

   ```csharp
   global using FS.Mediator.Features.RequestHandling.Core;
   global using FS.Mediator.Features.NotificationHandling.Core;
   global using FS.Mediator.Features.StreamHandling.Core;
   ```

3. Rename handler methods: `Handle` → `HandleAsync`, and calls: `Send` → `SendAsync`, `Publish` → `PublishAsync`.

   ```csharp
   public class GetUserHandler : IRequestHandler<GetUser, User>
   {
       public Task<User> HandleAsync(GetUser request, CancellationToken cancellationToken = default)
           => Task.FromResult(new User(request.Id, "Ada", "ada@example.com"));
   }
   ```

4. In behaviors, rename `Handle` → `HandleAsync` and pass the token to `next`:

   ```csharp
   public class TimingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
   {
       public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next,
           CancellationToken cancellationToken = default)
       {
           var response = await next(cancellationToken);
           return response;
       }
   }
   ```

5. Replace the registration:

   ```csharp
   services.AddFSMediator(typeof(Program).Assembly);
   services.AddPipelineBehavior(typeof(TimingBehavior<,>));
   ```

6. Replace injected `ISender` / `IPublisher` with `IMediator`.

## Differences to check

These do not show up as compile errors.

| Topic | FS.Mediator behavior | What to do |
|---|---|---|
| Notification publishing | Handlers run **concurrently** by default (`Task.WhenAll`). | If your handlers rely on running one after another, register `AddNotificationPublisher(NotificationPublishStrategy.Sequential)`. |
| Notification handler matching | Handlers are matched on the exact notification type. A handler for a base class or interface is not invoked for derived notifications. | Register handlers for the concrete types. |
| Lifetimes | `IMediator` and everything found by the scan are **scoped**. | Resolve `IMediator` from a scope; review handlers that assumed another lifetime. |
| Processors | Found by the scan, but run only when `AddRequestPreProcessorBehavior()` / `AddRequestPostProcessorBehavior()` are registered. Exceptions from post-processors are logged and swallowed. | Add the two calls; do not rely on a post-processor to fail a request. |
| Exception handling | FS.Mediator has its own model: `IExceptionHandler<TRequest, TResponse, TException>` with `context.SetResponse(...)`, active once `AddExceptionHandlingBehavior()` is registered. MediatR's exception handler and exception action interfaces have no drop-in equivalent. | Port handlers by hand; see [Exception handling](../configuration/exception-handling.md). |
| Open generic handlers | The scan skips open generic classes. | Register closed handler types yourself. |
| Behavior order | Registration order; the first registered is outermost. | Confirm your registration order expresses what you want. |
| Missing handler | `HandlerNotFoundException`. | Update tests that assert on the exception type. |

## What you gain

Things that are part of FS.Mediator and that you would otherwise add yourself or through other packages:

- Retry, circuit breaker and timeout behaviors for requests **and** streams, with presets
  ([Resilience](../resilience/overview.md)).
- Validation, exception handling with recovery responses, typed and global interceptors.
- Streaming behaviors that stay pull-driven, backpressure, stream operators
  ([Streaming](../streaming/overview.md)).
- OpenTelemetry-compatible traces and metrics and a circuit breaker health report, with no extra package
  ([Observability](../monitoring/metrics.md)).
- A `TimeProvider` seam through every time-dependent behavior ([Testing](../testing.md)).

## What FS.Mediator does not have

- No `ISender` / `IPublisher` interfaces.
- No polymorphic notification dispatch (see above).
- No source generator and no Native AOT support: dispatchers are built with `MakeGenericType` on first use of a
  request type.
- No multi-targeting: each major version targets one framework (11.x → `net11.0`).
