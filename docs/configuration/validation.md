# Validation Guide

## Overview

```mermaid
flowchart TD
    A[Request] --> B[Validation Behavior]
    B -->|Valid| C[Handler]
    B -->|Invalid| D[ValidationException]
    C --> E[Response]
```

FS.Mediator provides a first-class validation pipeline through the `IValidator<T>` interface. Validators run automatically before your handler executes, ensuring that only valid requests reach your business logic.

## The IValidator&lt;T&gt; Interface

```csharp
public interface IValidator<in TRequest>
{
    Task<ValidationResult> ValidateAsync(TRequest request, CancellationToken ct);
}
```

**Key Features**:
- Generic type parameter ties the validator to a specific request type
- Asynchronous validation supports database lookups and external checks
- Returns a `ValidationResult` containing zero or more `ValidationFailure` entries

## Creating a Validator

### Basic Example

```csharp
public class CreateUserCommandValidator : IValidator<CreateUserCommand>
{
    public Task<ValidationResult> ValidateAsync(
        CreateUserCommand request, CancellationToken ct)
    {
        var failures = new List<ValidationFailure>();

        if (string.IsNullOrWhiteSpace(request.Name))
            failures.Add(new ValidationFailure(nameof(request.Name), "Name is required."));

        if (string.IsNullOrWhiteSpace(request.Email))
            failures.Add(new ValidationFailure(nameof(request.Email), "Email is required."));
        else if (!request.Email.Contains('@'))
            failures.Add(new ValidationFailure(nameof(request.Email), "Email is not valid."));

        return Task.FromResult(new ValidationResult(failures));
    }
}
```

### Async Validator with Database Check

```csharp
public class CreateOrderCommandValidator : IValidator<CreateOrderCommand>
{
    private readonly IProductRepository _products;

    public CreateOrderCommandValidator(IProductRepository products)
    {
        _products = products;
    }

    public async Task<ValidationResult> ValidateAsync(
        CreateOrderCommand request, CancellationToken ct)
    {
        var failures = new List<ValidationFailure>();

        if (request.Quantity <= 0)
            failures.Add(new ValidationFailure(nameof(request.Quantity), "Quantity must be positive.", ValidationSeverity.Error));

        var product = await _products.GetByIdAsync(request.ProductId, ct);
        if (product is null)
            failures.Add(new ValidationFailure(nameof(request.ProductId), "Product not found.", ValidationSeverity.Error));
        else if (product.Stock < request.Quantity)
            failures.Add(new ValidationFailure(nameof(request.Quantity), "Insufficient stock.", ValidationSeverity.Warning));

        return new ValidationResult(failures);
    }
}
```

## Severity Levels

Each `ValidationFailure` can carry a severity level that determines how the pipeline treats it.

| Severity | Behavior | Use Case |
|----------|----------|----------|
| `Error` | Stops execution; throws `ValidationException` | Missing required fields, constraint violations |
| `Warning` | Logged but does not stop execution | Soft limits, deprecation notices |
| `Info` | Informational only; never blocks | Hints, suggestions |

```csharp
new ValidationFailure("Email", "Email domain is uncommon.", ValidationSeverity.Warning);
new ValidationFailure("Name", "Name is required.", ValidationSeverity.Error);
new ValidationFailure("Phone", "Consider adding a phone number.", ValidationSeverity.Info);
```

By default the validation behavior only throws `ValidationException` when at least one `Error`-level failure is present.

## Registration

### Auto-Scan (Recommended)

When you call `AddFSMediator` with assembly scanning, validators are discovered and registered automatically:

```csharp
builder.Services.AddFSMediator(typeof(Program).Assembly);
```

All classes implementing `IValidator<T>` in the scanned assemblies are registered with `Scoped` lifetime.

### Manual Registration

```csharp
builder.Services.AddFSMediator();
builder.Services.AddScoped<IValidator<CreateUserCommand>, CreateUserCommandValidator>();
builder.Services.AddScoped<IValidator<CreateOrderCommand>, CreateOrderCommandValidator>();
```

### Enabling the Validation Behavior

```csharp
builder.Services
    .AddFSMediator(typeof(Program).Assembly)
    .AddValidationBehavior();  // Adds the validation pipeline behavior
```

## Streaming Validation

For streaming requests (`IStreamRequest<T>`), validation runs once before the stream begins. If validation fails, the stream is never opened:

```mermaid
flowchart LR
    A[IStreamRequest] --> B{Validate}
    B -->|Valid| C[Open Stream]
    B -->|Invalid| D[ValidationException]
    C --> E[yield items...]
```

```csharp
public class SearchProductsQueryValidator : IValidator<SearchProductsQuery>
{
    public Task<ValidationResult> ValidateAsync(
        SearchProductsQuery request, CancellationToken ct)
    {
        var failures = new List<ValidationFailure>();

        if (string.IsNullOrWhiteSpace(request.SearchTerm))
            failures.Add(new ValidationFailure(nameof(request.SearchTerm), "Search term is required."));

        if (request.PageSize > 1000)
            failures.Add(new ValidationFailure(nameof(request.PageSize), "Page size cannot exceed 1000."));

        return Task.FromResult(new ValidationResult(failures));
    }
}
```

## Handling ValidationException

### In ASP.NET Controllers

```csharp
[ApiController]
[Route("api/[controller]")]
public class UsersController : ControllerBase
{
    private readonly IMediator _mediator;

    public UsersController(IMediator mediator) => _mediator = mediator;

    [HttpPost]
    public async Task<IActionResult> Create(CreateUserCommand command, CancellationToken ct)
    {
        try
        {
            var result = await _mediator.SendAsync(command, ct);
            return Ok(result);
        }
        catch (ValidationException ex)
        {
            var errors = ex.Failures
                .ToDictionary(f => f.PropertyName, f => new[] { f.ErrorMessage });
            return ValidationProblem(new ValidationProblemDetails(errors));
        }
    }
}
```

### In Minimal APIs

```csharp
app.MapPost("/api/users", async (CreateUserCommand command, IMediator mediator, CancellationToken ct) =>
{
    try
    {
        var result = await mediator.SendAsync(command, ct);
        return Results.Ok(result);
    }
    catch (ValidationException ex)
    {
        return Results.ValidationProblem(
            ex.Failures.ToDictionary(
                f => f.PropertyName,
                f => new[] { f.ErrorMessage }));
    }
});
```

### Global Exception Filter (Recommended)

```csharp
public class ValidationExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is ValidationException ex)
        {
            var errors = ex.Failures
                .ToDictionary(f => f.PropertyName, f => new[] { f.ErrorMessage });

            context.Result = new BadRequestObjectResult(
                new ValidationProblemDetails(errors));
            context.ExceptionHandled = true;
        }
    }
}
```

## Related Documentation
- [Core Interfaces](../api-reference/core-interfaces.md)
- [Exception Handling](exception-handling.md)
- [Interceptors Guide](interceptors.md)
- [Behavior Configuration](behaviors.md)
