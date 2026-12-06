using FS.Mediator.Extensions;
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.Processing.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Exceptions;
using FS.Mediator.Features.RequestHandling.Interceptors;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Exceptions;
using FS.Mediator.Features.Validation.Models;
using MediatorImpl = FS.Mediator.Features.RequestHandling.Implementation.Mediator;

namespace FS.Mediator.Tests.Pipeline;

// ---- A void request with every pipeline extension point attached ----
// Trace is shared by `with` copies, so global interceptors (which must not take dependencies, every TestHost resolves
// them) can report through the request itself.
public sealed record ArchiveOrder(string Id, bool Fail = false, bool Intercept = false) : IRequest
{
    public List<string> Trace { get; } = [];
}

public sealed class ArchiveOrderHandler(CallLog log) : IRequestHandler<ArchiveOrder>
{
    public Task HandleAsync(ArchiveOrder request, CancellationToken cancellationToken = default)
    {
        log.Add($"handler:{request.Id}");
        // Thrown synchronously on purpose: it must reach callers and behaviors unwrapped.
        if (request.Fail) throw new InvalidOperationException("archive failed");
        return Task.CompletedTask;
    }
}

public sealed class ArchiveOrderInterceptor(CallLog log) : IRequestInterceptor<ArchiveOrder, Unit>, IResponseInterceptor<ArchiveOrder, Unit>
{
    public Task<ArchiveOrder> InterceptRequestAsync(ArchiveOrder request, CancellationToken cancellationToken = default)
        => Task.FromResult(request.Intercept ? request with { Id = request.Id + "+typed" } : request);

    public Task<Unit> InterceptResponseAsync(ArchiveOrder request, Unit response, CancellationToken cancellationToken = default)
    {
        log.Add("response-typed");
        return Task.FromResult(response);
    }
}

public sealed class ArchiveOrderGlobalInterceptor : IGlobalRequestInterceptor, IGlobalResponseInterceptor
{
    public Task<object> InterceptRequestAsync(object request, CancellationToken cancellationToken = default)
    {
        var order = (ArchiveOrder)request;
        return Task.FromResult<object>(order.Intercept ? order with { Id = order.Id + "+global" } : order);
    }

    public bool ShouldIntercept(Type requestType) => requestType == typeof(ArchiveOrder);

    public Task<object?> InterceptResponseAsync(object request, object? response, CancellationToken cancellationToken = default)
    {
        ((ArchiveOrder)request).Trace.Add($"global-response:{response}");
        return Task.FromResult(response);
    }

    public bool ShouldIntercept(Type requestType, Type responseType)
        => requestType == typeof(ArchiveOrder) && responseType == typeof(Unit);
}

public sealed class ArchiveOrderProcessor(CallLog log) : IRequestPreProcessor<ArchiveOrder>, IRequestPostProcessor<ArchiveOrder, Unit>
{
    public Task ProcessAsync(ArchiveOrder request, CancellationToken cancellationToken = default)
    {
        log.Add("pre");
        return Task.CompletedTask;
    }

    public Task ProcessAsync(ArchiveOrder request, Unit response, CancellationToken cancellationToken = default)
    {
        log.Add("post");
        return Task.CompletedTask;
    }
}

public sealed class ArchiveOrderValidator : IValidator<ArchiveOrder>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(ArchiveOrder request, CancellationToken cancellationToken = default)
        => Task.FromResult<IEnumerable<ValidationFailure>>(string.IsNullOrEmpty(request.Id)
            ? [new ValidationFailure { PropertyName = nameof(request.Id), ErrorMessage = "Id is required" }]
            : []);
}

public sealed class ArchiveOrderRecovery(CallLog log) : IExceptionHandler<ArchiveOrder, Unit, InvalidOperationException>
{
    public Task HandleAsync(ExceptionHandlingContext<ArchiveOrder, Unit> context, InvalidOperationException exception,
        CancellationToken cancellationToken = default)
    {
        log.Add($"recovered:{exception.Message}");
        context.SetResponse(Unit.Value);
        return Task.CompletedTask;
    }
}

public sealed class VoidTracingBehavior<TRequest, TResponse>(CallLog log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken = default)
    {
        log.Add($"behavior:{typeof(TRequest).Name}/{typeof(TResponse).Name}");
        return await next(cancellationToken);
    }
}

// ---- Other void request shapes ----
public sealed record ArchiveWithoutHandler : IRequest;

/// <summary>A void request handled the pre-IRequest way, by an IRequestHandler of Unit.</summary>
public sealed record LegacyVoidRequest : IRequest;

public sealed class LegacyVoidRequestHandler(CallLog log) : IRequestHandler<LegacyVoidRequest, Unit>
{
    public Task<Unit> HandleAsync(LegacyVoidRequest request, CancellationToken cancellationToken = default)
    {
        log.Add("legacy");
        return Task.FromResult(Unit.Value);
    }
}

/// <summary>One request type answering with two response types.</summary>
public sealed record DualResponseRequest : IRequest<string>, IRequest<int>;

public sealed class DualResponseRequestHandler : IRequestHandler<DualResponseRequest, string>, IRequestHandler<DualResponseRequest, int>
{
    Task<string> IRequestHandler<DualResponseRequest, string>.HandleAsync(DualResponseRequest request, CancellationToken cancellationToken)
        => Task.FromResult("text");

    Task<int> IRequestHandler<DualResponseRequest, int>.HandleAsync(DualResponseRequest request, CancellationToken cancellationToken)
        => Task.FromResult(5);
}

public class VoidRequestTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Void_request_is_handled_by_its_scanned_handler()
    {
        var host = TestHost.Build();

        await host.Mediator.SendAsync(new ArchiveOrder("a"), Ct);

        Assert.Equal(["handler:a", "response-typed"], host.Log.Entries);
    }

    [Fact]
    public async Task Void_request_runs_the_full_pipeline_as_TRequest_Unit()
    {
        var host = TestHost.Build(s => s
            .AddPipelineBehavior(typeof(VoidTracingBehavior<,>))
            .AddValidationBehavior()
            .AddExceptionHandlingBehavior()
            .AddRequestPreProcessorBehavior()
            .AddRequestPostProcessorBehavior());
        var request = new ArchiveOrder("a", Intercept: true);

        await host.Mediator.SendAsync(request, Ct);

        // Typed then global request interceptors, behaviors in registration order, handler, post processor,
        // typed then global response interceptors.
        Assert.Equal(["behavior:ArchiveOrder/Unit", "pre", "handler:a+typed+global", "post", "response-typed"], host.Log.Entries);
        Assert.Equal(["global-response:()"], request.Trace);
    }

    [Fact]
    public async Task Void_request_is_validated()
    {
        var host = TestHost.Build(s => s.AddValidationBehavior());

        var ex = await Assert.ThrowsAsync<ValidationException>(() => host.Mediator.SendAsync(new ArchiveOrder(""), Ct));

        Assert.Equal("Id", Assert.Single(ex.Failures).PropertyName);
        Assert.Empty(host.Log.Entries);
    }

    [Fact]
    public async Task Void_request_failure_is_recovered_by_an_exception_handler_for_Unit()
    {
        var host = TestHost.Build(s => s.AddExceptionHandlingBehavior());

        await host.Mediator.SendAsync(new ArchiveOrder("a", Fail: true), Ct);

        Assert.Equal(["handler:a", "recovered:archive failed", "response-typed"], host.Log.Entries);
    }

    [Fact]
    public async Task Void_handler_exception_reaches_the_caller_unwrapped()
    {
        var host = TestHost.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.Mediator.SendAsync(new ArchiveOrder("a", Fail: true), Ct));

        Assert.Equal("archive failed", ex.Message);
    }

    [Fact]
    public async Task Void_request_without_handler_throws_HandlerNotFoundException_naming_the_void_handler()
    {
        var host = TestHost.Build();

        var viaContainer = await Assert.ThrowsAsync<HandlerNotFoundException>(() => host.Mediator.SendAsync(new ArchiveWithoutHandler(), Ct));
        var viaEmptyFactory = await Assert.ThrowsAsync<HandlerNotFoundException>(
            () => new MediatorImpl(_ => null!, _ => []).SendAsync(new ArchiveWithoutHandler(), Ct));

        Assert.Equal(typeof(IRequestHandler<ArchiveWithoutHandler>), viaContainer.HandlerType);
        Assert.Equal(typeof(IRequestHandler<ArchiveWithoutHandler>), viaEmptyFactory.HandlerType);
    }

    [Fact]
    public async Task Void_request_falls_back_to_a_Unit_handler()
    {
        var host = TestHost.Build();

        await host.Mediator.SendAsync(new LegacyVoidRequest(), Ct);

        Assert.Equal(["legacy"], host.Log.Entries);
    }

    [Fact]
    public async Task Void_request_is_routed_by_runtime_type_through_every_overload()
    {
        var host = TestHost.Build();
        IRequest asVoid = new ArchiveOrder("void");
        IRequest<Unit> asUnit = new ArchiveOrder("unit");

        await host.Mediator.SendAsync(asVoid, Ct);
        await host.Mediator.SendAsync(asUnit, Ct);
        var result = await host.Mediator.SendAsync<Unit>(new ArchiveOrder("typed"), Ct);

        Assert.Equal(Unit.Value, result);
        Assert.Equal(["handler:void", "handler:unit", "handler:typed"], host.Log.Entries.Where(e => e.StartsWith("handler")));
    }

    [Fact]
    public async Task Null_void_request_is_rejected()
    {
        var host = TestHost.Build();

        await Assert.ThrowsAsync<ArgumentNullException>(() => host.Mediator.SendAsync<ArchiveOrder>((ArchiveOrder)null!, Ct));
    }

    [Fact]
    public async Task A_request_type_with_two_response_types_dispatches_each_separately()
    {
        // The typed pipeline is cached per (request type, response type); a cache keyed by request type alone would
        // hand the string pipeline to the int call.
        var host = TestHost.Build();
        var request = new DualResponseRequest();

        Assert.Equal("text", await host.Mediator.SendAsync<string>(request, Ct));
        Assert.Equal(5, await host.Mediator.SendAsync<int>(request, Ct));
        Assert.Equal("text", await host.Mediator.SendAsync<string>(request, Ct));
    }

    [Fact]
    public async Task Overload_resolution_keeps_existing_calls_on_their_overloads()
    {
        // Compile-level check: the assignments below only compile with the expected return types, and the probe
        // records which IMediator member each call bound to.
        var probe = new OverloadProbe();
        IMediator mediator = probe;

        Task<string> withResponse = mediator.SendAsync(new Ping("x"), Ct);
        await withResponse;
        Assert.Equal("SendAsync<String>(IRequest<TResponse>)", probe.Called);

        Task unitRequest = mediator.SendAsync(new VoidCommand(1), Ct);
        await unitRequest;
        Assert.Equal("SendAsync(IRequest<Unit>)", probe.Called);

        Task voidRequest = mediator.SendAsync(new ArchiveOrder("a"), Ct);
        await voidRequest;
        Assert.Equal("SendAsync<ArchiveOrder>(TRequest)", probe.Called);

        IRequest<string> asInterface = new Ping("y");
        await mediator.SendAsync(asInterface, Ct);
        Assert.Equal("SendAsync<String>(IRequest<TResponse>)", probe.Called);
    }

    private sealed class OverloadProbe : IMediator
    {
        public string? Called { get; private set; }

        public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Called = $"SendAsync<{typeof(TResponse).Name}>(IRequest<TResponse>)";
            return Task.FromResult(default(TResponse)!);
        }

        public Task SendAsync(IRequest<Unit> request, CancellationToken cancellationToken = default)
        {
            Called = "SendAsync(IRequest<Unit>)";
            return Task.CompletedTask;
        }

        public Task SendAsync<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
        {
            Called = $"SendAsync<{typeof(TRequest).Name}>(TRequest)";
            return Task.CompletedTask;
        }

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task PublishAsync(object notification, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task PublishAsync<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification
            => throw new NotSupportedException();
    }
}
