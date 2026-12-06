using System.Diagnostics;
using FS.Mediator.Extensions;
using FS.Mediator.Features.CircuitBreaker.Behaviors;
using FS.Mediator.Features.CircuitBreaker.Exceptions;
using FS.Mediator.Features.CircuitBreaker.Models.Options;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Exceptions;
using FS.Mediator.Features.Retry.Models.Enums;
using FS.Mediator.Features.StreamHandling.Exceptions;
using FS.Mediator.Features.Telemetry;
using FS.Mediator.Features.Timeout.Exceptions;
using StreamTestExtensions = FS.Mediator.Tests.Streaming.StreamTestExtensions;

namespace FS.Mediator.Tests.Telemetry;

public class TelemetryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string RequestDuration = "fs.mediator.request.duration";
    private const string StreamDuration = "fs.mediator.stream.duration";
    private const string StreamItems = "fs.mediator.stream.items";
    private const string NotificationDuration = "fs.mediator.notification.duration";

    private static object? Tag(Activity activity, string key) => activity.GetTagItem(key);

    [Fact]
    public void Names_are_public_constants()
    {
        Assert.Equal("FS.Mediator", MediatorTelemetry.ActivitySourceName);
        Assert.Equal("FS.Mediator", MediatorTelemetry.MeterName);
    }

    // ---- SendAsync ----

    [Fact]
    public async Task Send_emits_one_span_and_a_duration_measured_with_the_injected_clock()
    {
        using var capture = new TelemetryCapture(typeof(TelemetrySlowPing));
        var host = TestHost.Build();

        var result = await host.Time.RunAsync(
            host.Mediator.SendAsync(new TelemetrySlowPing(TimeSpan.FromMilliseconds(250)), Ct), TimeSpan.FromMilliseconds(250));

        Assert.Equal("pong", result);
        var span = capture.Single();
        Assert.Equal("send TelemetrySlowPing", span.DisplayName);
        Assert.Equal(ActivityKind.Internal, span.Kind);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal("send", Tag(span, "fs.mediator.operation"));
        Assert.Equal(typeof(TelemetrySlowPing).FullName, Tag(span, "fs.mediator.request.type"));
        Assert.Equal("System.String", Tag(span, "fs.mediator.response.type"));
        Assert.Equal("success", Tag(span, "fs.mediator.outcome"));
        Assert.Null(Tag(span, "error.type"));
        Assert.Equal(["handler:send TelemetrySlowPing"], host.Log.Entries); // the handler runs inside the span

        var duration = Assert.Single(capture.MeasurementsOf(RequestDuration));
        Assert.Equal(0.25, duration.Value);
        Assert.Equal("s", duration.Unit);
        Assert.Equal(new Dictionary<string, object?>
        {
            ["fs.mediator.request.type"] = typeof(TelemetrySlowPing).FullName,
            ["fs.mediator.outcome"] = "success"
        }, duration.Tags);
    }

    [Fact]
    public async Task Failed_send_marks_the_span_as_error_and_rethrows_the_same_exception()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryFailingPing));
        var host = TestHost.Build();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => host.Mediator.SendAsync(new TelemetryFailingPing(), Ct));

        Assert.Same(TelemetryFailingPingHandler.Failure, thrown);
        var span = capture.Single();
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("ping failed", span.StatusDescription);
        Assert.Equal("error", Tag(span, "fs.mediator.outcome"));
        Assert.Equal("System.InvalidOperationException", Tag(span, "error.type"));
        var exceptionEvent = Assert.Single(span.Events);
        Assert.Equal("exception", exceptionEvent.Name);
        Assert.Contains(exceptionEvent.Tags, t => t is { Key: "exception.type", Value: "System.InvalidOperationException" });

        var duration = Assert.Single(capture.MeasurementsOf(RequestDuration));
        Assert.Equal("error", duration.Tags["fs.mediator.outcome"]);
        Assert.Equal("System.InvalidOperationException", duration.Tags["error.type"]);
    }

    [Fact]
    public async Task Send_cancelled_by_the_caller_is_reported_as_canceled_not_as_error()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryCanceledPing));
        var host = TestHost.Build();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Mediator.SendAsync(new TelemetryCanceledPing(), cts.Token));

        var span = capture.Single();
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal("canceled", Tag(span, "fs.mediator.outcome"));
        Assert.Null(Tag(span, "error.type"));
        Assert.Empty(span.Events);
        var duration = Assert.Single(capture.MeasurementsOf(RequestDuration));
        Assert.Equal("canceled", duration.Tags["fs.mediator.outcome"]);
        Assert.False(duration.Tags.ContainsKey("error.type"));
    }

    [Fact]
    public async Task A_request_sent_by_a_handler_gets_a_child_span()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryParentPing), typeof(TelemetryChildPing));
        var host = TestHost.Build();

        await host.Mediator.SendAsync(new TelemetryParentPing(), Ct);

        var parent = Assert.Single(capture.Activities, a => a.DisplayName == "send TelemetryParentPing");
        var child = Assert.Single(capture.Activities, a => a.DisplayName == "send TelemetryChildPing");
        Assert.Equal(parent.SpanId, child.ParentSpanId);
        Assert.Equal(parent.TraceId, child.TraceId);
    }

    [Fact]
    public async Task One_span_covers_every_retry_and_each_retry_is_counted()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryRetryPing));
        var host = TestHost.Build(s => s.AddRetryBehavior(o =>
        {
            o.MaxRetryAttempts = 3;
            o.InitialDelay = TimeSpan.FromMilliseconds(10);
            o.Strategy = RetryStrategy.FixedDelay;
            o.ShouldRetryPredicate = ex => ex is TransientTestException;
        }));

        var result = await host.Time.RunAsync(host.Mediator.SendAsync(new TelemetryRetryPing("r"), Ct), TimeSpan.FromMilliseconds(10));

        Assert.Equal("recovered", result);
        Assert.Equal("success", Tag(capture.Single(), "fs.mediator.outcome"));
        var retries = capture.MeasurementsOf("fs.mediator.retry.attempts");
        Assert.Equal(2, retries.Count);
        Assert.All(retries, m =>
        {
            Assert.Equal(1, m.Value);
            Assert.Equal("{attempt}", m.Unit);
            Assert.Equal("send", m.Tags["fs.mediator.operation"]);
        });
        Assert.Equal(0.02, Assert.Single(capture.MeasurementsOf(RequestDuration)).Value, precision: 10);
    }

    [Fact]
    public async Task Void_requests_report_Unit_as_response_type()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryVoidCommand));
        var host = TestHost.Build();

        await host.Mediator.SendAsync(new TelemetryVoidCommand(), Ct);

        Assert.Equal(typeof(Unit).FullName, Tag(capture.Single(), "fs.mediator.response.type"));
    }

    [Fact]
    public async Task Generic_request_types_are_named_without_assembly_details()
    {
        const string genericFull = "FS.Mediator.Tests.Telemetry.TelemetryGenericPing<System.Int32>";
        const string nestedFull = "FS.Mediator.Tests.Telemetry.TelemetryHolder`1+NestedPing<System.String>";
        using var capture = new TelemetryCapture(("TelemetryGenericPing<Int32>", genericFull), ("NestedPing<String>", nestedFull));
        var host = TestHost.Build();

        Assert.Equal(7, await host.Mediator.SendAsync(new TelemetryGenericPing<int>(7), Ct));
        Assert.Equal("nested", await host.Mediator.SendAsync(new TelemetryHolder<string>.NestedPing(), Ct));

        var generic = Assert.Single(capture.Activities, a => a.DisplayName == "send TelemetryGenericPing<Int32>");
        Assert.Equal(genericFull, Tag(generic, "fs.mediator.request.type"));
        Assert.Equal("System.Int32", Tag(generic, "fs.mediator.response.type"));
        var nested = Assert.Single(capture.Activities, a => a.DisplayName == "send NestedPing<String>");
        Assert.Equal(nestedFull, Tag(nested, "fs.mediator.request.type"));
    }

    [Fact]
    public async Task Nothing_is_created_for_operations_no_listener_samples()
    {
        // Other tests' listeners may be attached, but none of them samples this type: as if nobody listened.
        var ambient = Activity.Current;
        var host = TestHost.Build();

        Assert.Equal("pong", await host.Mediator.SendAsync(new TelemetryUnobservedPing(), Ct));

        Assert.Equal([$"handler:{ambient?.DisplayName ?? "none"}"], host.Log.Entries);
    }

    // ---- CreateStream ----

    [Fact]
    public async Task Stream_span_covers_the_whole_enumeration_and_counts_items()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryNumbers));
        var host = TestHost.Build();

        var items = await host.Time.RunAsync(
            host.Mediator.CreateStream(new TelemetryNumbers(3, TimeSpan.FromSeconds(1)), Ct).ToListAsync(Ct).AsTask(), TimeSpan.FromSeconds(1));

        Assert.Equal([1, 2, 3], items);
        var span = capture.Single();
        Assert.Equal("stream TelemetryNumbers", span.DisplayName);
        Assert.Equal("stream", Tag(span, "fs.mediator.operation"));
        Assert.Equal(typeof(TelemetryNumbers).FullName, Tag(span, "fs.mediator.request.type"));
        Assert.Equal("System.Int32", Tag(span, "fs.mediator.response.type"));
        Assert.Equal(3L, Tag(span, "fs.mediator.stream.item_count"));
        Assert.Equal("success", Tag(span, "fs.mediator.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        // The handler keeps running under the stream span after every item, not only before the first one.
        Assert.Equal(["item1:stream TelemetryNumbers", "item2:stream TelemetryNumbers", "item3:stream TelemetryNumbers"], host.Log.Entries);

        var counted = capture.MeasurementsOf(StreamItems);
        Assert.Equal(3, counted.Count);
        Assert.All(counted, m => Assert.Equal("{item}", m.Unit));
        var duration = Assert.Single(capture.MeasurementsOf(StreamDuration));
        Assert.Equal(3.0, duration.Value);
        Assert.Equal("success", duration.Tags["fs.mediator.outcome"]);
    }

    [Fact]
    public async Task Stream_span_ends_when_the_consumer_stops_early()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryEarlyExitStream));
        var host = TestHost.Build();

        await foreach (var item in host.Mediator.CreateStream(new TelemetryEarlyExitStream(), Ct))
        {
            if (item == 2) break;
        }

        var span = capture.Single();
        Assert.Equal("abandoned", Tag(span, "fs.mediator.outcome"));
        Assert.Equal(2L, Tag(span, "fs.mediator.stream.item_count"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal("abandoned", Assert.Single(capture.MeasurementsOf(StreamDuration)).Tags["fs.mediator.outcome"]);
    }

    [Fact]
    public async Task Failed_stream_marks_the_span_as_error_with_the_items_delivered_before()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryFailingStream));
        var host = TestHost.Build();
        var delivered = new List<int>();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => StreamTestExtensions.CollectIntoAsync(host.Mediator.CreateStream(new TelemetryFailingStream(), Ct), delivered, Ct));

        Assert.Equal("stream failed", thrown.Message);
        Assert.Equal([1, 2], delivered);
        var span = capture.Single();
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("System.InvalidOperationException", Tag(span, "error.type"));
        Assert.Equal(2L, Tag(span, "fs.mediator.stream.item_count"));
        Assert.Equal("error", Assert.Single(capture.MeasurementsOf(StreamDuration)).Tags["fs.mediator.outcome"]);
    }

    [Fact]
    public async Task Stream_cancelled_by_the_caller_is_reported_as_canceled()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryCanceledStream));
        var host = TestHost.Build();
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in host.Mediator.CreateStream(new TelemetryCanceledStream(), cts.Token))
            {
                if (item == 1) await cts.CancelAsync();
            }
        });

        var span = capture.Single();
        Assert.Equal("canceled", Tag(span, "fs.mediator.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal(1L, Tag(span, "fs.mediator.stream.item_count"));
    }

    [Fact]
    public async Task Missing_stream_handler_is_reported_inside_the_span()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryUnhandledStream));
        var host = TestHost.Build();

        await Assert.ThrowsAsync<HandlerNotFoundException>(() => host.Mediator.CreateStream(new TelemetryUnhandledStream(), Ct).ToListAsync(Ct).AsTask());

        var span = capture.Single();
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal(typeof(HandlerNotFoundException).FullName, Tag(span, "error.type"));
        Assert.Equal(0L, Tag(span, "fs.mediator.stream.item_count"));
    }

    [Fact]
    public async Task Stream_failing_while_being_disposed_is_reported_as_error()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryDisposeFailsStream));
        var host = TestHost.Build();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in host.Mediator.CreateStream(new TelemetryDisposeFailsStream(), Ct)) break;
        });

        Assert.Equal("dispose failed", thrown.Message);
        var span = capture.Single();
        Assert.Equal("error", Tag(span, "fs.mediator.outcome"));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
    }

    [Fact]
    public async Task Untyped_CreateStream_emits_a_single_span()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryBoxedStream));
        var host = TestHost.Build();

        var items = await host.Mediator.CreateStream((object)new TelemetryBoxedStream(), Ct).ToListAsync(Ct).AsTask();

        Assert.Equal(["a", "b"], items);
        Assert.Equal(2L, Tag(capture.Single(), "fs.mediator.stream.item_count"));
    }

    [Fact]
    public async Task Streaming_retries_are_counted_with_the_stream_operation()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryRetryStream));
        var host = TestHost.Build(s => s.AddStreamingRetryBehavior(o =>
        {
            o.MaxRetryAttempts = 3;
            o.InitialDelay = TimeSpan.FromMilliseconds(10);
            o.RetryStrategy = RetryStrategy.FixedDelay;
            o.ShouldRetryPredicate = ex => ex is TransientTestException;
        }));

        var items = await host.Time.RunAsync(
            host.Mediator.CreateStream(new TelemetryRetryStream("s"), Ct).ToListAsync(Ct).AsTask(), TimeSpan.FromMilliseconds(10));

        Assert.Equal([1], items);
        var retries = capture.MeasurementsOf("fs.mediator.retry.attempts");
        Assert.Equal(2, retries.Count);
        Assert.All(retries, m => Assert.Equal("stream", m.Tags["fs.mediator.operation"]));
    }

    // ---- PublishAsync ----

    [Fact]
    public async Task Publish_emits_a_span_with_the_handler_count()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryEvent));
        var host = TestHost.Build();

        await host.Mediator.PublishAsync(new TelemetryEvent(), Ct);

        var span = capture.Single();
        Assert.Equal("publish TelemetryEvent", span.DisplayName);
        Assert.Equal("publish", Tag(span, "fs.mediator.operation"));
        Assert.Equal(typeof(TelemetryEvent).FullName, Tag(span, "fs.mediator.notification.type"));
        Assert.Equal(2, Tag(span, "fs.mediator.notification.handler_count"));
        Assert.Equal("success", Tag(span, "fs.mediator.outcome"));
        Assert.Equal(["first:publish TelemetryEvent"], host.Log.Entries);
        var duration = Assert.Single(capture.MeasurementsOf(NotificationDuration));
        Assert.Equal(typeof(TelemetryEvent).FullName, duration.Tags["fs.mediator.notification.type"]);
        Assert.Equal("success", duration.Tags["fs.mediator.outcome"]);
    }

    [Fact]
    public async Task Failed_publish_marks_the_span_as_error()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryFailingEvent));
        var host = TestHost.Build();

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Mediator.PublishAsync((object)new TelemetryFailingEvent(), Ct));

        var span = capture.Single();
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("handler failed", span.StatusDescription);
        Assert.Equal("error", Assert.Single(capture.MeasurementsOf(NotificationDuration)).Tags["fs.mediator.outcome"]);
    }

    [Fact]
    public async Task Publish_without_handlers_still_emits_a_span()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryUnhandledEvent));
        var host = TestHost.Build();

        await host.Mediator.PublishAsync(new TelemetryUnhandledEvent(), Ct);

        var span = capture.Single();
        Assert.Equal(0, Tag(span, "fs.mediator.notification.handler_count"));
        Assert.Equal("success", Tag(span, "fs.mediator.outcome"));
    }

    // ---- Resilience metrics ----

    [Fact]
    public async Task Circuit_breaker_counts_transitions_and_rejections()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryBreakerPing));
        var host = TestHost.Build(s => s.AddCircuitBreakerBehavior(o =>
        {
            o.MinimumThroughput = 1;
            o.FailureThresholdPercentage = 100;
            o.DurationOfBreak = TimeSpan.FromSeconds(30);
            o.TrialRequestCount = 1;
        }));

        await Assert.ThrowsAsync<TransientTestException>(() => host.Mediator.SendAsync(new TelemetryBreakerPing(Fail: true), Ct));
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => host.Mediator.SendAsync(new TelemetryBreakerPing(Fail: false), Ct));
        host.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal("ok", await host.Mediator.SendAsync(new TelemetryBreakerPing(Fail: false), Ct));

        var transitions = capture.MeasurementsOf("fs.mediator.circuit_breaker.transitions");
        Assert.Equal(["open", "half_open", "closed"], transitions.Select(m => m.Tags["fs.mediator.circuit_breaker.state"]));
        Assert.All(transitions, m => Assert.Equal("send", m.Tags["fs.mediator.operation"]));
        var rejection = Assert.Single(capture.MeasurementsOf("fs.mediator.circuit_breaker.rejections"));
        Assert.Equal("send", rejection.Tags["fs.mediator.operation"]);
        Assert.Equal("{call}", rejection.Unit);
    }

    [Fact]
    public async Task Streaming_circuit_breaker_counts_transitions_and_rejections()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryBreakerStream));
        var host = TestHost.Build(s => s.AddStreamingCircuitBreakerBehavior(o =>
        {
            o.MinimumThroughput = 1;
            o.FailureThresholdPercentage = 100;
            o.DurationOfBreak = TimeSpan.FromSeconds(30);
            o.TrialRequestCount = 1;
        }));

        await Assert.ThrowsAsync<StreamingOperationException>(
            () => host.Mediator.CreateStream(new TelemetryBreakerStream(Fail: true), Ct).ToListAsync(Ct).AsTask());
        await Assert.ThrowsAsync<StreamingOperationException>(
            () => host.Mediator.CreateStream(new TelemetryBreakerStream(Fail: false), Ct).ToListAsync(Ct).AsTask());
        host.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal([1], await host.Mediator.CreateStream(new TelemetryBreakerStream(Fail: false), Ct).ToListAsync(Ct).AsTask());

        var transitions = capture.MeasurementsOf("fs.mediator.circuit_breaker.transitions");
        Assert.Equal(["open", "half_open", "closed"], transitions.Select(m => m.Tags["fs.mediator.circuit_breaker.state"]));
        Assert.All(transitions, m => Assert.Equal("stream", m.Tags["fs.mediator.operation"]));
        Assert.Equal("stream", Assert.Single(capture.MeasurementsOf("fs.mediator.circuit_breaker.rejections")).Tags["fs.mediator.operation"]);
    }

    [Fact]
    public void Circuit_state_created_outside_the_behavior_records_no_transition()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryBreakerPing));
        var state = new CircuitBreakerState(new CircuitBreakerOptions { MinimumThroughput = 1, FailureThresholdPercentage = 100 }, new TestTimeProvider());

        state.RecordResult(false, new TransientTestException());

        Assert.False(state.ShouldAllowRequest()); // opened, but there is no request type to report
        Assert.Empty(capture.MeasurementsOf("fs.mediator.circuit_breaker.transitions"));
    }

    [Fact]
    public async Task Request_timeouts_are_counted()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryHangingPing));
        var host = TestHost.Build(s => s.AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(1)));

        var send = host.Mediator.SendAsync(new TelemetryHangingPing(), Ct);
        await host.Time.WaitForTimersAsync(2); // the timeout and the handler's delay
        host.Time.Advance(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAsync<MediatorTimeoutException>(() => send);
        var timeout = Assert.Single(capture.MeasurementsOf("fs.mediator.timeouts"));
        Assert.Equal("send", timeout.Tags["fs.mediator.operation"]);
        Assert.Equal("{timeout}", timeout.Unit);
        Assert.Equal(typeof(MediatorTimeoutException).FullName, Tag(capture.Single(), "error.type"));
    }

    [Fact]
    public async Task Stream_timeouts_are_counted()
    {
        using var capture = new TelemetryCapture(typeof(TelemetryHangingStream));
        var host = TestHost.Build(s => s.AddStreamingTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(1)));

        var run = host.Mediator.CreateStream(new TelemetryHangingStream(), Ct).ToListAsync(Ct).AsTask();
        await host.Time.WaitForTimersAsync(2);
        host.Time.Advance(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAsync<MediatorTimeoutException>(() => run);
        Assert.Equal("stream", Assert.Single(capture.MeasurementsOf("fs.mediator.timeouts")).Tags["fs.mediator.operation"]);
    }
}
