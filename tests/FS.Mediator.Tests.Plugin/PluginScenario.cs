using FS.Mediator.Features.RequestHandling.Core;

namespace FS.Mediator.Tests.Plugin;

/// <summary>
/// Entry point the host calls through reflection: pushes every plugin message through every dispatch path (typed and
/// untyped) so each static cache of the mediator sees a plugin type.
/// </summary>
public static class PluginScenario
{
    public static async Task<string> RunAsync(IMediator mediator, CancellationToken cancellationToken)
    {
        var results = new List<string>
        {
            await mediator.SendAsync(new PluginPing("a"), cancellationToken),
            (await mediator.SendAsync(new PluginCompute(21), cancellationToken)).Value.ToString(),
            await mediator.SendAsync(new PluginFailing(), cancellationToken)
        };

        var voidRequest = new PluginVoid();
        await mediator.SendAsync(voidRequest, cancellationToken);
        await mediator.SendAsync((IRequest<Unit>)voidRequest, cancellationToken);
        results.Add("void:" + voidRequest.Calls);

        var items = new List<int>();
        await foreach (var item in mediator.CreateStream(new PluginCount(2), cancellationToken))
            items.Add(item);
        await foreach (var item in mediator.CreateStream((object)new PluginCount(1), cancellationToken))
            items.Add((int)item!);
        results.Add("stream:" + string.Join(",", items));

        var notification = new PluginNotification();
        await mediator.PublishAsync(notification, cancellationToken);
        await mediator.PublishAsync((object)notification, cancellationToken);
        results.Add("published:" + notification.Received);

        return string.Join("|", results);
    }
}
