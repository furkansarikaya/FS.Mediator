using System.Runtime.CompilerServices;
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.ExceptionHandling.Models;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.StreamHandling.Core;

namespace FS.Mediator.Tests.Plugin;

/// <summary>Request with a host-defined response type (the dispatcher cache lives in a non-collectible generic).</summary>
public sealed record PluginPing(string Text) : IRequest<string>;

public sealed class PluginPingHandler : IRequestHandler<PluginPing, string>
{
    public Task<string> HandleAsync(PluginPing request, CancellationToken cancellationToken = default)
        => Task.FromResult("pong:" + request.Text);
}

/// <summary>Response type defined by the plugin itself.</summary>
public sealed record PluginResult(int Value);

public sealed record PluginCompute(int Value) : IRequest<PluginResult>;

public sealed class PluginComputeHandler : IRequestHandler<PluginCompute, PluginResult>
{
    public Task<PluginResult> HandleAsync(PluginCompute request, CancellationToken cancellationToken = default)
        => Task.FromResult(new PluginResult(request.Value * 2));
}

public sealed record PluginVoid : IRequest
{
    public int Calls { get; set; }
}

public sealed class PluginVoidHandler : IRequestHandler<PluginVoid>
{
    public Task HandleAsync(PluginVoid request, CancellationToken cancellationToken = default)
    {
        request.Calls++;
        return Task.CompletedTask;
    }
}

public sealed record PluginCount(int To) : IStreamRequest<int>;

public sealed class PluginCountHandler : IStreamRequestHandler<PluginCount, int>
{
    public async IAsyncEnumerable<int> HandleAsync(PluginCount request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 1; i <= request.To; i++)
        {
            await Task.CompletedTask;
            yield return i;
        }
    }
}

public sealed record PluginNotification : INotification
{
    public int Received { get; set; }
}

public sealed class PluginNotificationHandler : INotificationHandler<PluginNotification>
{
    public Task HandleAsync(PluginNotification notification, CancellationToken cancellationToken = default)
    {
        notification.Received++;
        return Task.CompletedTask;
    }
}

public sealed class PluginException(string message) : Exception(message);

public sealed record PluginFailing : IRequest<string>;

public sealed class PluginFailingHandler : IRequestHandler<PluginFailing, string>
{
    public Task<string> HandleAsync(PluginFailing request, CancellationToken cancellationToken = default)
        => throw new PluginException("plugin failure");
}

public sealed class PluginExceptionHandler : IExceptionHandler<PluginFailing, string, PluginException>
{
    public Task HandleAsync(ExceptionHandlingContext<PluginFailing, string> context, PluginException exception,
        CancellationToken cancellationToken = default)
    {
        context.SetResponse("handled:" + exception.Message);
        return Task.CompletedTask;
    }
}
