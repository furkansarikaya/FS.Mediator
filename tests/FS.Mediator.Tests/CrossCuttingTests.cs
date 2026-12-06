using FS.Mediator.Extensions;
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;
using FS.Mediator.Features.Processing.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Exceptions;
using FS.Mediator.Features.Validation.Models;
using FS.Mediator.Features.Validation.Models.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests;

// ---- Validation ----
public record CreateUser(string Name) : IRequest<string>;

public class CreateUserHandler : IRequestHandler<CreateUser, string>
{
    public Task<string> HandleAsync(CreateUser request, CancellationToken cancellationToken = default)
        => Task.FromResult($"created:{request.Name}");
}

public class CreateUserValidator : IValidator<CreateUser>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(CreateUser request, CancellationToken cancellationToken = default)
    {
        IEnumerable<ValidationFailure> failures = string.IsNullOrWhiteSpace(request.Name)
            ? [new ValidationFailure { PropertyName = nameof(request.Name), ErrorMessage = "Name is required", Severity = ValidationSeverity.Error }]
            : [];
        return Task.FromResult(failures);
    }
}

// ---- Exception handling ----
public record Divide(int A, int B) : IRequest<int>;

public class DivideHandler : IRequestHandler<Divide, int>
{
    public Task<int> HandleAsync(Divide request, CancellationToken cancellationToken = default)
        => Task.FromResult(request.A / request.B);
}

public class DivideByZeroRecovery : IExceptionHandler<Divide, int, DivideByZeroException>
{
    public Task HandleAsync(ExceptionHandlingContext<Divide, int> context, DivideByZeroException exception, CancellationToken cancellationToken = default)
    {
        context.SetResponse(-1);
        return Task.CompletedTask;
    }
}

public record Explode : IRequest<int>;

public class ExplodeHandler : IRequestHandler<Explode, int>
{
    public Task<int> HandleAsync(Explode request, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("boom");
}

// ---- Timeout ----
public record SlowRequest(TimeSpan Delay) : IRequest<string>;

public class SlowRequestHandler(TimeProvider time) : IRequestHandler<SlowRequest, string>
{
    public async Task<string> HandleAsync(SlowRequest request, CancellationToken cancellationToken = default)
    {
        await Task.Delay(request.Delay, time, cancellationToken);
        return "done";
    }
}

// ---- Pre / post processors ----
public record Traced(string Value) : IRequest<string>;

public class TracedHandler(CallLog log) : IRequestHandler<Traced, string>
{
    public Task<string> HandleAsync(Traced request, CancellationToken cancellationToken = default)
    {
        log.Add("handler");
        return Task.FromResult(request.Value.ToUpperInvariant());
    }
}

public class TracedPreProcessor(CallLog log) : IRequestPreProcessor<Traced>
{
    public Task ProcessAsync(Traced request, CancellationToken cancellationToken = default)
    {
        log.Add("pre");
        return Task.CompletedTask;
    }
}

public class TracedPostProcessor(CallLog log) : IRequestPostProcessor<Traced, string>
{
    public Task ProcessAsync(Traced request, string response, CancellationToken cancellationToken = default)
    {
        log.Add($"post:{response}");
        return Task.CompletedTask;
    }
}

// ---- Custom behavior ordering ----
public class OuterBehavior<TRequest, TResponse>(CallLog log) : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        log.Add("outer:before");
        var response = await next(cancellationToken);
        log.Add("outer:after");
        return response;
    }
}

public class InnerBehavior<TRequest, TResponse>(CallLog log) : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        log.Add("inner:before");
        var response = await next(cancellationToken);
        log.Add("inner:after");
        return response;
    }
}

public class CrossCuttingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Validation_passes_valid_request()
    {
        var (mediator, _, _) = TestHost.Build(s => s.AddValidationBehavior());

        Assert.Equal("created:ada", await mediator.SendAsync(new CreateUser("ada"), Ct));
    }

    [Fact]
    public async Task Validation_rejects_invalid_request_with_structured_failures()
    {
        var (mediator, _, _) = TestHost.Build(s => s.AddValidationBehavior());

        var ex = await Assert.ThrowsAsync<ValidationException>(() => mediator.SendAsync(new CreateUser(""), Ct));

        var failure = Assert.Single(ex.Failures);
        Assert.Equal("Name", failure.PropertyName);
        Assert.Equal(["Name is required"], ex.FailuresByProperty["Name"]);
    }

    [Fact]
    public async Task ExceptionHandler_recovers_with_response()
    {
        var (mediator, _, _) = TestHost.Build(s => s.AddExceptionHandlingBehavior());

        Assert.Equal(-1, await mediator.SendAsync(new Divide(1, 0), Ct));
        Assert.Equal(5, await mediator.SendAsync(new Divide(10, 2), Ct));
    }

    [Fact]
    public async Task ExceptionHandler_rethrows_unhandled_exceptions_by_default()
    {
        var (mediator, _, _) = TestHost.Build(s => s.AddExceptionHandlingBehavior());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => mediator.SendAsync(new Explode(), Ct));
        Assert.Equal("boom", ex.Message);
    }

    [Fact]
    public async Task Timeout_wraps_expired_request_in_MediatorTimeoutException()
    {
        var timeout = TimeSpan.FromSeconds(5);
        var host = TestHost.Build(s => s.AddTimeoutBehavior(o => o.DefaultTimeout = timeout));

        var send = host.Mediator.SendAsync(new SlowRequest(TimeSpan.FromSeconds(10)), Ct);
        await host.Time.WaitForTimersAsync(2); // timeout timer + handler delay
        host.Time.Advance(timeout);

        var ex = await Assert.ThrowsAsync<MediatorTimeoutException>(() => send);

        Assert.Equal(typeof(SlowRequest), ex.RequestType);
        Assert.Equal(timeout, ex.ConfiguredTimeout);
    }

    [Fact]
    public async Task Timeout_lets_fast_requests_through()
    {
        var host = TestHost.Build(s => s.AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(5)));

        var send = host.Mediator.SendAsync(new SlowRequest(TimeSpan.FromSeconds(1)), Ct);
        await host.Time.WaitForTimersAsync(2);
        host.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("done", await send);
    }

    [Fact]
    public async Task Timeout_does_not_wrap_caller_cancellation()
    {
        var host = TestHost.Build(s => s.AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(30)));
        using var cts = new CancellationTokenSource();

        var send = host.Mediator.SendAsync(new SlowRequest(TimeSpan.FromSeconds(10)), cts.Token);
        await host.Time.WaitForTimersAsync(2);
        await cts.CancelAsync();

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);

        Assert.IsNotType<MediatorTimeoutException>(ex);
    }

    [Fact]
    public async Task Processors_run_before_and_after_handler()
    {
        var (mediator, log, _) = TestHost.Build(s => s
            .AddRequestPreProcessorBehavior()
            .AddRequestPostProcessorBehavior());

        Assert.Equal("ABC", await mediator.SendAsync(new Traced("abc"), Ct));
        Assert.Equal(["pre", "handler", "post:ABC"], log.Entries);
    }

    [Fact]
    public async Task Behaviors_run_in_registration_order_first_is_outermost()
    {
        var (mediator, log, _) = TestHost.Build(s => s
            .AddPipelineBehavior(typeof(OuterBehavior<,>))
            .AddPipelineBehavior(typeof(InnerBehavior<,>)));

        await mediator.SendAsync(new Traced("x"), Ct);

        Assert.Equal(["outer:before", "inner:before", "handler", "inner:after", "outer:after"], log.Entries);
    }
}
