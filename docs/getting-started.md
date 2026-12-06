# Getting started

## Requirements

FS.Mediator 11.x targets `net11.0`. On .NET 10 use FS.Mediator 10.x; see the
[version table](migration/upgrading.md#version-compatibility).

The package has no NuGet dependencies. It uses `Microsoft.Extensions.DependencyInjection.Abstractions` and
`Microsoft.Extensions.Logging.Abstractions` from the .NET shared framework, so the host application needs a
dependency injection container and, for the built-in behaviors, `ILogger<T>` (`services.AddLogging()`; ASP.NET Core
and the generic host register it for you).

## Install

```bash
dotnet add package FS.Mediator
```

## 1. Define a request and its handler

```csharp
using FS.Mediator.Features.RequestHandling.Core;

public record User(int Id, string Name);

public record GetUser(int Id) : IRequest<User>;

public class GetUserHandler : IRequestHandler<GetUser, User>
{
    public Task<User> HandleAsync(GetUser request, CancellationToken cancellationToken = default)
        => Task.FromResult(new User(request.Id, "Ada"));
}
```

## 2. Register the mediator

```csharp
using FS.Mediator.Extensions;

builder.Services.AddFSMediator(typeof(Program).Assembly);
```

`AddFSMediator` registers `IMediator` and scans the given assemblies for handlers, validators, exception handlers,
processors and interceptors. Called without arguments it scans the calling assembly.

## 3. Send it

```csharp
public class UsersController(IMediator mediator)
{
    public Task<User> Get(int id, CancellationToken ct) => mediator.SendAsync(new GetUser(id), ct);
}
```

## 4. Add behaviors when you need them

No behavior is active until you register it. The first one registered is the outermost:

```csharp
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.Timeout.Models.Enums;

builder.Services
    .AddFSMediator(typeof(Program).Assembly)
    .AddLoggingBehavior()                         // outermost: sees the final outcome
    .AddValidationBehavior()                      // rejects invalid requests before any retry
    .AddRetryBehavior(RetryPreset.Conservative)   // retries the timeout + handler below
    .AddTimeoutBehavior(TimeoutPreset.ExternalApi); // innermost: 15 s per attempt
```

## A complete console program

```csharp
using FS.Mediator.Extensions;
using FS.Mediator.Features.RequestHandling.Core;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLogging();
services.AddFSMediator(typeof(Program).Assembly);

await using var provider = services.BuildServiceProvider();
using var scope = provider.CreateScope();
var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

var user = await mediator.SendAsync(new GetUser(42));
Console.WriteLine(user.Name);

public record User(int Id, string Name);
public record GetUser(int Id) : IRequest<User>;

public class GetUserHandler : IRequestHandler<GetUser, User>
{
    public Task<User> HandleAsync(GetUser request, CancellationToken cancellationToken = default)
        => Task.FromResult(new User(request.Id, "Ada"));
}
```

A console project needs the `Microsoft.Extensions.DependencyInjection` and `Microsoft.Extensions.Logging` packages for
the container itself; web and worker projects already have them.

## Next steps

- [Core concepts](basic-concepts.md): void requests, notifications, streams
- [Behaviors](configuration/behaviors.md): what is built in and how ordering works
- [Testing](testing.md): deterministic tests with a fake clock
