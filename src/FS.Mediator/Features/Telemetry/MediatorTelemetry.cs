namespace FS.Mediator.Features.Telemetry;

/// <summary>
/// Names under which FS.Mediator publishes OpenTelemetry-compatible traces and metrics. The library uses only
/// <see cref="System.Diagnostics.ActivitySource"/> and <see cref="System.Diagnostics.Metrics.Meter"/>, so no
/// OpenTelemetry package is needed; instrumentation is always on and costs next to nothing until something listens.
/// </summary>
/// <remarks>
/// <para>Subscribe with the OpenTelemetry SDK:</para>
/// <code>
/// builder.Services.AddOpenTelemetry()
///     .WithTracing(t => t.AddSource(MediatorTelemetry.ActivitySourceName))
///     .WithMetrics(m => m.AddMeter(MediatorTelemetry.MeterName));
/// </code>
/// <para>
/// <b>Spans</b> (kind <c>Internal</c>), one per operation, wrapping interceptors, pipeline behaviors and handlers:
/// <c>send {RequestType}</c> for <c>SendAsync</c>, <c>stream {RequestType}</c> for <c>CreateStream</c> (from the
/// first <c>MoveNextAsync</c> until the stream completes, fails or is disposed early) and
/// <c>publish {NotificationType}</c> for <c>PublishAsync</c>. The type in the span name is the short type name.
/// Tags: <c>fs.mediator.operation</c> (<c>send</c>/<c>stream</c>/<c>publish</c>), <c>fs.mediator.request.type</c> or
/// <c>fs.mediator.notification.type</c> (namespace-qualified type name), <c>fs.mediator.response.type</c> (send and
/// stream), <c>fs.mediator.notification.handler_count</c> (publish), <c>fs.mediator.stream.item_count</c> (stream),
/// <c>fs.mediator.outcome</c> and, on failure, <c>error.type</c> plus an <c>exception</c> event and status
/// <c>Error</c>.
/// </para>
/// <para>
/// <b>Outcome</b> (<c>fs.mediator.outcome</c>): <c>success</c>; <c>error</c> (status <c>Error</c>, <c>error.type</c>
/// set); <c>canceled</c> (an <see cref="OperationCanceledException"/> while the caller's token was cancelled: not an
/// error); <c>abandoned</c> (streams only: the consumer disposed the stream before its end).
/// </para>
/// <para><b>Metrics</b> (tags hold type names only, never request values, so cardinality stays bounded):</para>
/// <list type="bullet">
/// <item><c>fs.mediator.request.duration</c> (histogram, <c>s</c>): request type, outcome, error.type.</item>
/// <item><c>fs.mediator.stream.duration</c> (histogram, <c>s</c>): request type, outcome, error.type.</item>
/// <item><c>fs.mediator.stream.items</c> (counter, <c>{item}</c>): request type; one per item delivered.</item>
/// <item><c>fs.mediator.notification.duration</c> (histogram, <c>s</c>): notification type, outcome, error.type.</item>
/// <item><c>fs.mediator.retry.attempts</c> (counter, <c>{attempt}</c>): request type, operation; one per retry
/// (the initial attempt is not counted).</item>
/// <item><c>fs.mediator.circuit_breaker.transitions</c> (counter, <c>{transition}</c>): request type, operation,
/// <c>fs.mediator.circuit_breaker.state</c> (the state entered: <c>closed</c>/<c>open</c>/<c>half_open</c>).</item>
/// <item><c>fs.mediator.circuit_breaker.rejections</c> (counter, <c>{call}</c>): request type, operation.</item>
/// <item><c>fs.mediator.timeouts</c> (counter, <c>{timeout}</c>): request type, operation.</item>
/// </list>
/// <para>
/// Durations are measured with the <see cref="TimeProvider"/> registered in the container (the system clock when
/// none is registered).
/// </para>
/// </remarks>
public static class MediatorTelemetry
{
    /// <summary>Name of the <see cref="System.Diagnostics.ActivitySource"/> that emits FS.Mediator spans.</summary>
    public const string ActivitySourceName = "FS.Mediator";

    /// <summary>Name of the <see cref="System.Diagnostics.Metrics.Meter"/> that emits FS.Mediator metrics.</summary>
    public const string MeterName = "FS.Mediator";
}
