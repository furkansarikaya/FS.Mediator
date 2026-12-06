using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.Processing.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Interceptors;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Features.Validation.Models;

namespace FS.Mediator.Tests.Registration;

// Types picked up by AddFSMediator's assembly scan. They only target request/notification types declared
// here, so the scan of the test assembly that every TestHost performs does not change other tests.
// Each scanned class also implements a non-generic (IDisposable) and an unrelated generic interface
// (IComparable<T>) so the interface filters see non-matching interfaces too.

public record RegScanRequest(string Value) : IRequest<string>;

public record RegScanOtherRequest(int Value) : IRequest<int>;

public record RegScanStream(int Count) : IStreamRequest<int>;

public record RegScanNotification : INotification;

/// <summary>Counts how often scan-registered notification handlers run (a fresh instance per test host).</summary>
public sealed class RegScanCounter
{
    private int _count;
    public int Count => _count;
    public void Hit() => Interlocked.Increment(ref _count);
}

/// <summary>One class playing every handler role: request, stream and notification.</summary>
public sealed class RegScanMultiRoleHandler(RegScanCounter counter) :
    IRequestHandler<RegScanRequest, string>,
    IStreamRequestHandler<RegScanStream, int>,
    INotificationHandler<RegScanNotification>,
    IComparable<RegScanMultiRoleHandler>,
    IDisposable
{
    public Task<string> HandleAsync(RegScanRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(request.Value);

    public async IAsyncEnumerable<int> HandleAsync(RegScanStream request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < request.Count; i++)
        {
            yield return i;
        }

        await Task.CompletedTask;
    }

    public Task HandleAsync(RegScanNotification notification, CancellationToken cancellationToken = default)
    {
        counter.Hit();
        return Task.CompletedTask;
    }

    public int CompareTo(RegScanMultiRoleHandler? other) => 0;
    public void Dispose() { }
}

public sealed class RegScanOtherRequestHandler : IRequestHandler<RegScanOtherRequest, int>
{
    public Task<int> HandleAsync(RegScanOtherRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(request.Value);
}

public record RegScanVoidRequest : IRequest;

/// <summary>A void request handler next to a notification handler, so both scans see one class.</summary>
public sealed class RegScanVoidRequestHandler(RegScanCounter counter) :
    IRequestHandler<RegScanVoidRequest>,
    INotificationHandler<RegScanVoidNotification>,
    IComparable<RegScanVoidRequestHandler>,
    IDisposable
{
    public Task HandleAsync(RegScanVoidRequest request, CancellationToken cancellationToken = default)
    {
        counter.Hit();
        return Task.CompletedTask;
    }

    public Task HandleAsync(RegScanVoidNotification notification, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public int CompareTo(RegScanVoidRequestHandler? other) => 0;
    public void Dispose() { }
}

public record RegScanVoidNotification : INotification;

// ---- Types the scan must skip ----

public abstract class RegScanAbstractHandler : INotificationHandler<RegScanNotification>
{
    public abstract Task HandleAsync(RegScanNotification notification, CancellationToken cancellationToken = default);
}

public interface IRegScanHandlerContract : IRequestHandler<RegScanRequest, string>;

public struct RegScanStructHandler : INotificationHandler<RegScanNotification>
{
    public Task HandleAsync(RegScanNotification notification, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

/// <summary>
/// Open generic implementations of every scanned contract. They cannot be activated as written by the scan
/// (closed service type + open implementation type), so the scan must skip them; before the fix they made
/// BuildServiceProvider throw for every consumer of the assembly.
/// </summary>
public sealed class RegScanOpenGenericNotificationHandler<TNotification> : INotificationHandler<TNotification>
    where TNotification : INotification
{
    public Task HandleAsync(TNotification notification, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

public sealed class RegScanOpenGenericRequestHandler<TRequest> : IRequestHandler<TRequest, string>
    where TRequest : IRequest<string>
{
    public Task<string> HandleAsync(TRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult("open");
}

public sealed class RegScanOpenGenericVoidRequestHandler<TRequest> : IRequestHandler<TRequest>
    where TRequest : IRequest
{
    public Task HandleAsync(TRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class RegScanOpenGenericValidator<TRequest> : IValidator<TRequest>
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(TRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult<IEnumerable<ValidationFailure>>([]);
}

public sealed class RegScanOpenGenericExceptionHandler<TRequest, TResponse> : IExceptionHandler<TRequest, TResponse, Exception>
{
    public Task HandleAsync(ExceptionHandlingContext<TRequest, TResponse> context, Exception exception, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

public sealed class RegScanOpenGenericPreProcessor<TRequest> : IRequestPreProcessor<TRequest>
{
    public Task ProcessAsync(TRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class RegScanOpenGenericInterceptor<TRequest, TResponse> : IRequestInterceptor<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public Task<TRequest> InterceptRequestAsync(TRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(request);
}

// ---- Validators, exception handlers, processors, typed interceptors ----

public sealed class RegScanValidator : IValidator<RegScanRequest>, IValidator<RegScanOtherRequest>,
    IComparable<RegScanValidator>, IDisposable
{
    public Task<IEnumerable<ValidationFailure>> ValidateAsync(RegScanRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult<IEnumerable<ValidationFailure>>([]);

    public Task<IEnumerable<ValidationFailure>> ValidateAsync(RegScanOtherRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult<IEnumerable<ValidationFailure>>([]);

    public int CompareTo(RegScanValidator? other) => 0;
    public void Dispose() { }
}

public sealed class RegScanExceptionHandler :
    IExceptionHandler<RegScanRequest, string, InvalidOperationException>,
    IExceptionHandler<RegScanRequest, string, ArgumentException>,
    IComparable<RegScanExceptionHandler>,
    IDisposable
{
    public Task HandleAsync(ExceptionHandlingContext<RegScanRequest, string> context, InvalidOperationException exception, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task HandleAsync(ExceptionHandlingContext<RegScanRequest, string> context, ArgumentException exception, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public int CompareTo(RegScanExceptionHandler? other) => 0;
    public void Dispose() { }
}

public sealed class RegScanProcessor : IRequestPreProcessor<RegScanRequest>, IRequestPostProcessor<RegScanRequest, string>,
    IComparable<RegScanProcessor>, IDisposable
{
    public Task ProcessAsync(RegScanRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task ProcessAsync(RegScanRequest request, string response, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public int CompareTo(RegScanProcessor? other) => 0;
    public void Dispose() { }
}

public sealed class RegScanInterceptor : IRequestInterceptor<RegScanRequest, string>, IResponseInterceptor<RegScanRequest, string>,
    IComparable<RegScanInterceptor>, IDisposable
{
    public Task<RegScanRequest> InterceptRequestAsync(RegScanRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(request);

    public Task<string> InterceptResponseAsync(RegScanRequest request, string response, CancellationToken cancellationToken = default)
        => Task.FromResult(response);

    public int CompareTo(RegScanInterceptor? other) => 0;
    public void Dispose() { }
}

/// <summary>Response-only typed interceptor so the scan's request-or-response condition sees both outcomes.</summary>
public sealed class RegScanResponseOnlyInterceptor : IResponseInterceptor<RegScanOtherRequest, int>
{
    public Task<int> InterceptResponseAsync(RegScanOtherRequest request, int response, CancellationToken cancellationToken = default)
        => Task.FromResult(response);
}

/// <summary>
/// Global interceptor contract used only for the manual AddGlobal*Interceptor APIs. It is abstract on purpose:
/// the assembly scan skips abstract types, so it never becomes a global interceptor for the other tests.
/// </summary>
public abstract class RegAbstractGlobalInterceptor : IGlobalRequestInterceptor, IGlobalResponseInterceptor
{
    public abstract Task<object> InterceptRequestAsync(object request, CancellationToken cancellationToken = default);
    public abstract Task<object?> InterceptResponseAsync(object request, object? response, CancellationToken cancellationToken = default);
}
