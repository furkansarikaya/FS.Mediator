using FS.Mediator.Extensions;
using FS.Mediator.Features.ExceptionHandling.Behaviors;
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.Processing.Behaviors;
using FS.Mediator.Features.Processing.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.Timeout.Behaviors;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Models.Options;
using FS.Mediator.Features.Validation.Behaviors;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Exceptions;
using FS.Mediator.Features.Validation.Models;
using FS.Mediator.Features.Validation.Models.Enums;
using FS.Mediator.Tests.Pipeline.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FS.Mediator.Tests.Pipeline;

// ---- Validation ----
public sealed record PlaceOrder(string Sku, int Quantity) : IRequest<string>;

public sealed class PlaceOrderHandler(CallLog log) : IRequestHandler<PlaceOrder, string>
{
    public Task<string> HandleAsync(PlaceOrder request, CancellationToken cancellationToken = default)
    {
        log.Add("handler");
        return Task.FromResult($"ordered:{request.Quantity}x{request.Sku}");
    }
}

/// <summary>Errors for missing SKU, a warning for large quantities.</summary>
public sealed class PlaceOrderRulesValidator : IValidator<PlaceOrder>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(PlaceOrder request, CancellationToken cancellationToken = default)
    {
        var failures = new List<ValidationFailure>();
        if (string.IsNullOrEmpty(request.Sku))
            failures.Add(new ValidationFailure { PropertyName = nameof(request.Sku), ErrorMessage = "SKU is required", ErrorCode = "required", AttemptedValue = request.Sku });
        if (request.Quantity > 100)
            failures.Add(new ValidationFailure { PropertyName = nameof(request.Quantity), ErrorMessage = "Large order", Severity = ValidationSeverity.Warning });
        return Task.FromResult<IEnumerable<ValidationFailure>>(failures);
    }
}

/// <summary>An informational note for quantities over 10.</summary>
public sealed class PlaceOrderHintsValidator : IValidator<PlaceOrder>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(PlaceOrder request, CancellationToken cancellationToken = default)
        => Task.FromResult<IEnumerable<ValidationFailure>>(request.Quantity > 10
            ? [new ValidationFailure { PropertyName = nameof(request.Quantity), ErrorMessage = "Consider bulk pricing", Severity = ValidationSeverity.Info }]
            : []);
}

// ---- Exception handling ----
public sealed record RecoverFromBase : IRequest<int>;

public sealed class RecoverFromBaseHandler : IRequestHandler<RecoverFromBase, int>
{
    public Task<int> HandleAsync(RecoverFromBase request, CancellationToken cancellationToken = default)
        => throw new ArgumentNullException("value");
}

/// <summary>Handles ArgumentException, so it also catches ArgumentNullException via the type-hierarchy walk.</summary>
public sealed class RecoverFromBaseArgumentHandler : IExceptionHandler<RecoverFromBase, int, ArgumentException>
{
    public Task HandleAsync(ExceptionHandlingContext<RecoverFromBase, int> context, ArgumentException exception, CancellationToken cancellationToken = default)
    {
        context.SetResponse(context.Request is not null && context.Exception == exception ? 7 : -1);
        return Task.CompletedTask;
    }
}

public sealed record ObservedFailure : IRequest<int>;

public sealed class ObservedFailureHandler : IRequestHandler<ObservedFailure, int>
{
    public Task<int> HandleAsync(ObservedFailure request, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("observed");
}

/// <summary>Sees the exception but sets no response, so it stays unhandled.</summary>
public sealed class ObservedFailureObserver(CallLog log) : IExceptionHandler<ObservedFailure, int, Exception>
{
    public Task HandleAsync(ExceptionHandlingContext<ObservedFailure, int> context, Exception exception, CancellationToken cancellationToken = default)
    {
        log.Add($"observed:{exception.Message}");
        return Task.CompletedTask;
    }
}

// ---- Pre / post processors ----
public sealed record Processed(string Value) : IRequest<string>;

public sealed class ProcessedHandler(CallLog log) : IRequestHandler<Processed, string>
{
    public Task<string> HandleAsync(Processed request, CancellationToken cancellationToken = default)
    {
        log.Add("handler");
        return Task.FromResult(request.Value);
    }
}

public sealed class ProcessedPreProcessorA(CallLog log) : IRequestPreProcessor<Processed>
{
    public Task ProcessAsync(Processed request, CancellationToken cancellationToken = default)
    {
        log.Add("pre-a");
        return request.Value == "reject" ? Task.FromException(new UnauthorizedAccessException("rejected")) : Task.CompletedTask;
    }
}

public sealed class ProcessedPreProcessorB(CallLog log) : IRequestPreProcessor<Processed>
{
    public Task ProcessAsync(Processed request, CancellationToken cancellationToken = default)
    {
        log.Add("pre-b");
        return Task.CompletedTask;
    }
}

public sealed class ProcessedFailingPostProcessor(CallLog log) : IRequestPostProcessor<Processed, string>
{
    public Task ProcessAsync(Processed request, string response, CancellationToken cancellationToken = default)
    {
        log.Add("post-failing");
        throw new InvalidOperationException("post failed");
    }
}

public sealed class ProcessedPostProcessor(CallLog log) : IRequestPostProcessor<Processed, string>
{
    public Task ProcessAsync(Processed request, string response, CancellationToken cancellationToken = default)
    {
        log.Add($"post:{response}");
        return Task.CompletedTask;
    }
}

public class ValidationBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Warnings_and_infos_are_logged_but_do_not_block()
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddValidationBehavior());

        Assert.Equal("ordered:150xA1", await host.Mediator.SendAsync(new PlaceOrder("A1", 150), Ct));

        var entries = logs.For("FS.Mediator.Features.Validation");
        Assert.Contains(entries, e => e.Level == LogLevel.Warning && e.Message.Contains("PlaceOrder.Quantity: Large order"));
        Assert.Contains(entries, e => e.Level == LogLevel.Debug && e.Message.Contains("PlaceOrder.Quantity: Consider bulk pricing"));
    }

    [Fact]
    public async Task Only_error_failures_are_reported_and_the_handler_is_not_called()
    {
        var host = TestHost.Build(s => s.AddValidationBehavior());

        var ex = await Assert.ThrowsAsync<ValidationException>(() => host.Mediator.SendAsync(new PlaceOrder("", 150), Ct));

        var error = Assert.Single(ex.Failures);
        Assert.Equal("Sku", error.PropertyName);
        Assert.Equal("required", error.ErrorCode);
        Assert.Equal("", error.AttemptedValue);
        Assert.Empty(host.Log.Entries);
    }

    [Fact]
    public async Task Valid_request_passes_through()
    {
        var host = TestHost.Build(s => s.AddValidationBehavior());

        Assert.Equal("ordered:1xA1", await host.Mediator.SendAsync(new PlaceOrder("A1", 1), Ct));
    }

    [Fact]
    public async Task Request_without_validators_passes_through()
    {
        var host = TestHost.Build(s => s.AddValidationBehavior());

        Assert.Equal("Pong: v", await host.Mediator.SendAsync(new Ping("v"), Ct));
    }

    [Fact]
    public void Constructor_rejects_null_dependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new ValidationBehavior<PlaceOrder, string>(null!, NullLogger<ValidationBehavior<PlaceOrder, string>>.Instance));
        Assert.Throws<ArgumentNullException>(() => new ValidationBehavior<PlaceOrder, string>([], null!));
    }
}

public class ExceptionHandlingBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Handler_for_a_base_exception_type_recovers_and_is_logged()
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddExceptionHandlingBehavior());

        Assert.Equal(7, await host.Mediator.SendAsync(new RecoverFromBase(), Ct));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Exception handled for RecoverFromBase by ArgumentNullException"));
    }

    [Fact]
    public async Task Handled_exception_logging_can_be_disabled()
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddExceptionHandlingBehavior(o => o.LogHandledExceptions = false));

        Assert.Equal(7, await host.Mediator.SendAsync(new RecoverFromBase(), Ct));
        Assert.Empty(logs.For("FS.Mediator.Features.ExceptionHandling"));
    }

    [Fact]
    public async Task Handler_that_sets_no_response_leaves_the_exception_unhandled()
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddExceptionHandlingBehavior());

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Mediator.SendAsync(new ObservedFailure(), Ct));

        Assert.Equal(["observed:observed"], host.Log.Entries);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Unhandled exception for ObservedFailure"));
    }

    [Fact]
    public async Task Unhandled_exception_is_swallowed_without_logging_when_configured()
    {
        var (host, logs) = PipelineHost.BuildWithLogs(s => s.AddExceptionHandlingBehavior(o =>
        {
            o.RethrowUnhandledExceptions = false;
            o.LogUnhandledExceptions = false;
        }));

        Assert.Equal(0, await host.Mediator.SendAsync(new ObservedFailure(), Ct));
        Assert.Equal(0, await host.Mediator.SendAsync(new Explode(), Ct)); // no exception handler at all
        Assert.Empty(logs.For("FS.Mediator.Features.ExceptionHandling"));
    }

    [Fact]
    public async Task Missing_options_use_the_defaults()
    {
        var host = TestHost.Build();
        var behavior = new ExceptionHandlingBehavior<ObservedFailure, int>(
            host.Services, NullLogger<ExceptionHandlingBehavior<ObservedFailure, int>>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => behavior.HandleAsync(new ObservedFailure(),
            _ => throw new InvalidOperationException("observed"), Ct));
        Assert.Equal(5, await behavior.HandleAsync(new ObservedFailure(), _ => Task.FromResult(5), Ct));
    }

    [Fact]
    public void Constructor_rejects_null_dependencies()
    {
        var services = TestHost.Build().Services;

        Assert.Throws<ArgumentNullException>(() => new ExceptionHandlingBehavior<ObservedFailure, int>(null!, NullLogger<ExceptionHandlingBehavior<ObservedFailure, int>>.Instance));
        Assert.Throws<ArgumentNullException>(() => new ExceptionHandlingBehavior<ObservedFailure, int>(services, null!));
    }
}

public class ProcessorBehaviorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TestHarness Host, CapturingLoggerProvider Logs) Build()
        => PipelineHost.BuildWithLogs(s => s.AddRequestPreProcessorBehavior().AddRequestPostProcessorBehavior());

    [Fact]
    public async Task All_processors_run_and_a_failing_post_processor_does_not_change_the_response()
    {
        var (host, logs) = Build();

        Assert.Equal("ok", await host.Mediator.SendAsync(new Processed("ok"), Ct));

        Assert.Equal(["pre-a", "pre-b", "handler", "post-failing", "post:ok"], host.Log.Entries);
        var error = Assert.Single(logs.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("Post-processor ProcessedFailingPostProcessor failed for Processed", error.Message);
        Assert.IsType<InvalidOperationException>(error.Exception);
    }

    [Fact]
    public async Task Failing_pre_processor_stops_the_pipeline()
    {
        var (host, _) = Build();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.Mediator.SendAsync(new Processed("reject"), Ct));

        Assert.Equal(["pre-a"], host.Log.Entries);
    }

    [Fact]
    public async Task Requests_without_processors_go_straight_to_the_handler()
    {
        var (host, _) = Build();

        Assert.Equal("Pong: p", await host.Mediator.SendAsync(new Ping("p"), Ct));
    }

    [Fact]
    public void Constructors_reject_null_dependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new RequestPreProcessorBehavior<Processed, string>(null!, NullLogger<RequestPreProcessorBehavior<Processed, string>>.Instance));
        Assert.Throws<ArgumentNullException>(() => new RequestPreProcessorBehavior<Processed, string>([], null!));
        Assert.Throws<ArgumentNullException>(() => new RequestPostProcessorBehavior<Processed, string>(null!, NullLogger<RequestPostProcessorBehavior<Processed, string>>.Instance));
        Assert.Throws<ArgumentNullException>(() => new RequestPostProcessorBehavior<Processed, string>([], null!));
    }
}

public class TimeoutBehaviorTests
{
    [Fact]
    public void Constructor_rejects_null_dependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new TimeoutBehavior<SlowRequest, string>(null!, new TimeoutOptions()));
        Assert.Throws<ArgumentNullException>(() => new TimeoutBehavior<SlowRequest, string>(NullLogger<TimeoutBehavior<SlowRequest, string>>.Instance, null!));
    }

    [Fact]
    public async Task Defaults_to_the_system_clock()
    {
        var behavior = new TimeoutBehavior<SlowRequest, string>(
            NullLogger<TimeoutBehavior<SlowRequest, string>>.Instance, new TimeoutOptions { DefaultTimeout = TimeSpan.FromHours(1) });

        Assert.Equal("fast", await behavior.HandleAsync(new SlowRequest(TimeSpan.Zero), _ => Task.FromResult("fast"),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MediatorTimeoutException_without_inner_exception_describes_the_timeout()
    {
        var ex = new MediatorTimeoutException(typeof(SlowRequest), TimeSpan.FromSeconds(2.5));

        Assert.Equal($"Request 'SlowRequest' timed out after {2.5:F1} seconds.", ex.Message); // formatted with the current culture
        Assert.Equal(typeof(SlowRequest), ex.RequestType);
        Assert.Equal(TimeSpan.FromSeconds(2.5), ex.ConfiguredTimeout);
        Assert.Null(ex.InnerException);
    }
}
