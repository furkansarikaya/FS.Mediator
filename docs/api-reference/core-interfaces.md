# Core Interfaces Reference

## Interface Architecture Overview

```mermaid
flowchart TD
    A[Client] -->|IRequest<T>| B[Mediator]
    B -->|IRequestHandler| C[Handler]
    B -->|IPipelineBehavior| D[Behaviors]
    D --> C
    C -->|TResponse| B
    B -->|TResponse| A
```

## Fundamental Interfaces

### IRequest<TResponse>
**Purpose**: Base marker interface for all request types

```mermaid
flowchart LR
    Client -->|Create| Request[IRequest<T>]
    Request -->|Send| Mediator
```

**Key Features**:
- Generic type parameter defines response type
- No required members (pure marker interface)
- Enables strong typing of request/response pairs

**Example**:
```csharp
// Query example
public record GetUserByIdQuery(int UserId) : IRequest<UserDto>;

// Command example
public record CreateUserCommand(string Name, string Email) : IRequest<CreationResult>;

// Response DTO
public record UserDto(int Id, string Name, string Email);
```

### IRequestHandler<TRequest, TResponse>
**Purpose**: Processes specific request types

```mermaid
flowchart LR
    Mediator -->|Dispatch| Handler[IRequestHandler]
    Handler -->|Execute| BusinessLogic
    BusinessLogic -->|Return| Handler
    Handler -->|TResponse| Mediator
```

**Implementation Guide**:
1. One handler per request type
2. Should contain minimal logic
3. Coordinate domain services

**Full Example**:
```csharp
public class GetUserHandler : IRequestHandler<GetUserByIdQuery, UserDto>
{
    private readonly IUserRepository _repository;
    
    public GetUserHandler(IUserRepository repository)
    {
        _repository = repository;
    }

    public async Task<UserDto> HandleAsync(
        GetUserByIdQuery query, 
        CancellationToken ct)
    {
        var user = await _repository.GetByIdAsync(query.UserId, ct);
        return new UserDto(user);
    }
}
```

## Pipeline Interfaces

### IPipelineBehavior<TRequest, TResponse>
**Purpose**: Middleware for cross-cutting concerns

```mermaid
flowchart TD
    A[Request] --> B[Behavior1]
    B --> C[Behavior2]
    C --> D[Handler]
    D --> C
    C --> B
    B --> A
```

**Common Use Cases**:
1. Logging
2. Validation
3. Retry mechanisms
4. Performance monitoring

**Advanced Example**:
```csharp
public class ValidationBehavior<TRequest, TResponse> 
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly IValidator<TRequest> _validator;

    public ValidationBehavior(IValidator<TRequest> validator)
    {
        _validator = validator;
    }

    public async Task<TResponse> HandleAsync(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken ct)
    {
        var results = await _validator.ValidateAsync(request, ct);
        if (!results.IsValid)
        {
            throw new ValidationException(results.Errors);
        }
        
        return await next();
    }
}
```

## Specialized Interfaces

### Streaming Interfaces
```mermaid
sequenceDiagram
    Client->>+Mediator: IStreamRequest<T>
    Mediator->>+Handler: IStreamRequestHandler
    Handler-->>-Mediator: IAsyncEnumerable<T>
    Mediator-->>-Client: IAsyncEnumerable<T>
```

**Streaming Example**:
```csharp
public record UserSearchQuery(string SearchTerm) : IStreamRequest<UserDto>;

public class UserSearchHandler : IStreamRequestHandler<UserSearchQuery, UserDto>
{
    public async IAsyncEnumerable<UserDto> HandleAsync(
        UserSearchQuery query,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var user in _repository.SearchAsync(query.SearchTerm, ct))
        {
            yield return new UserDto(user);
        }
    }
}
```

## Validation Interface

### IValidator&lt;TRequest&gt;
**Purpose**: Validates requests before handler execution

```csharp
public interface IValidator<in TRequest>
{
    Task<ValidationResult> ValidateAsync(TRequest request, CancellationToken ct);
}
```

**Usage**:
```csharp
public class CreateUserValidator : IValidator<CreateUserCommand>
{
    public Task<ValidationResult> ValidateAsync(CreateUserCommand request, CancellationToken ct)
    {
        var failures = new List<ValidationFailure>();
        if (string.IsNullOrWhiteSpace(request.Name))
            failures.Add(new ValidationFailure(nameof(request.Name), "Name is required."));
        return Task.FromResult(new ValidationResult(failures));
    }
}
```

See the [Validation Guide](../configuration/validation.md) for severity levels and streaming validation.

## Exception Handling Interface

### IExceptionHandler&lt;TRequest, TResponse, TException&gt;
**Purpose**: Handles specific exception types thrown during request processing

```csharp
public interface IExceptionHandler<in TRequest, TResponse, in TException>
    where TRequest : notnull
    where TException : Exception
{
    Task HandleAsync(
        TRequest request,
        TException exception,
        ExceptionHandlingContext<TResponse> context,
        CancellationToken ct);
}
```

**Usage**:
```csharp
public class NotFoundHandler : IExceptionHandler<GetUserQuery, UserDto, UserNotFoundException>
{
    public Task HandleAsync(
        GetUserQuery request, UserNotFoundException exception,
        ExceptionHandlingContext<UserDto> context, CancellationToken ct)
    {
        context.SetResponse(UserDto.Empty);
        return Task.CompletedTask;
    }
}
```

See the [Exception Handling Guide](../configuration/exception-handling.md) for type hierarchy resolution and options.

## Processor Interfaces

### IRequestPreProcessor&lt;TRequest&gt;
**Purpose**: Runs logic before the handler executes

```csharp
public interface IRequestPreProcessor<in TRequest>
    where TRequest : notnull
{
    Task ProcessAsync(TRequest request, CancellationToken ct);
}
```

### IRequestPostProcessor&lt;TRequest, TResponse&gt;
**Purpose**: Runs logic after the handler completes successfully

```csharp
public interface IRequestPostProcessor<in TRequest, in TResponse>
    where TRequest : notnull
{
    Task ProcessAsync(TRequest request, TResponse response, CancellationToken ct);
}
```

See the [Pre/Post Processor Guide](../configuration/processors.md) for use cases and exception isolation.

## Best Practices

```mermaid
flowchart TD
    A[Good Practices] --> B[Single Responsibility]
    A --> C[Explicit Dependencies]
    A --> D[Async All The Way]
    A --> E[Proper Cancellation]
    A --> F[Minimal Logic in Handlers]
```

1. **Handler Design**:
   - Thin handlers (delegate to domain services)
   - Pure functions when possible
   - Avoid business logic in behaviors

2. **Performance Considerations**:
   - Avoid expensive operations in behaviors
   - Use ValueTask for hot paths
   - Consider handler pooling for high throughput

## Next Steps
- [Behavior Configuration](behaviors.md)
- [Streaming Guide](streaming.md)
- [Configuration Reference](configuration.md)