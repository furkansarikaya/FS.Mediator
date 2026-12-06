using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using FS.Mediator.Features.CircuitBreaker.Models.Enums;

namespace FS.Mediator.Features.Telemetry;

/// <summary>
/// The process-wide <see cref="ActivitySource"/>, <see cref="Meter"/> and instruments behind
/// <see cref="MediatorTelemetry"/>. Every recording helper checks first whether anything listens, so the cost
/// without a listener is one field read.
/// </summary>
internal static class MediatorInstrumentation
{
    public const string OperationTag = "fs.mediator.operation";
    public const string RequestTypeTag = "fs.mediator.request.type";
    public const string ResponseTypeTag = "fs.mediator.response.type";
    public const string NotificationTypeTag = "fs.mediator.notification.type";
    public const string HandlerCountTag = "fs.mediator.notification.handler_count";
    public const string ItemCountTag = "fs.mediator.stream.item_count";
    public const string OutcomeTag = "fs.mediator.outcome";
    public const string CircuitStateTag = "fs.mediator.circuit_breaker.state";
    public const string ErrorTypeTag = "error.type";

    public const string Send = "send";
    public const string Stream = "stream";
    public const string Publish = "publish";

    public const string Success = "success";
    public const string Error = "error";
    public const string Canceled = "canceled";
    public const string Abandoned = "abandoned";

    private static readonly string? Version = typeof(MediatorInstrumentation).Assembly.GetName().Version?.ToString();

    // In-process dispatch is usually far below the HTTP defaults' first bucket (5 ms), so the buckets start lower.
    private static readonly InstrumentAdvice<double> DurationAdvice = new()
    {
        HistogramBucketBoundaries = [0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30]
    };

    public static readonly ActivitySource Source = new(MediatorTelemetry.ActivitySourceName, Version);

    public static readonly Meter Meter = new(MediatorTelemetry.MeterName, Version);

    public static readonly Histogram<double> RequestDuration = Meter.CreateHistogram(
        "fs.mediator.request.duration", "s", "Duration of mediator requests (SendAsync), including interceptors and behaviors.",
        tags: null, DurationAdvice);

    public static readonly Histogram<double> StreamDuration = Meter.CreateHistogram(
        "fs.mediator.stream.duration", "s", "Duration of mediator streams (CreateStream), from the first read until the stream ends.",
        tags: null, DurationAdvice);

    public static readonly Counter<long> StreamItems = Meter.CreateCounter<long>(
        "fs.mediator.stream.items", "{item}", "Items delivered by mediator streams.");

    public static readonly Histogram<double> NotificationDuration = Meter.CreateHistogram(
        "fs.mediator.notification.duration", "s", "Duration of notification publishing (PublishAsync), all handlers included.",
        tags: null, DurationAdvice);

    public static readonly Counter<long> RetryAttempts = Meter.CreateCounter<long>(
        "fs.mediator.retry.attempts", "{attempt}", "Retries started by the retry behaviors (the initial attempt is not counted).");

    public static readonly Counter<long> CircuitBreakerTransitions = Meter.CreateCounter<long>(
        "fs.mediator.circuit_breaker.transitions", "{transition}", "Circuit breaker state transitions, tagged with the state entered.");

    public static readonly Counter<long> CircuitBreakerRejections = Meter.CreateCounter<long>(
        "fs.mediator.circuit_breaker.rejections", "{call}", "Calls rejected because their circuit breaker was open.");

    public static readonly Counter<long> Timeouts = Meter.CreateCounter<long>(
        "fs.mediator.timeouts", "{timeout}", "Requests and streams stopped by the timeout behaviors.");

    public static bool IsRequestInstrumented => Source.HasListeners() || RequestDuration.Enabled;

    public static bool IsStreamInstrumented => Source.HasListeners() || StreamDuration.Enabled || StreamItems.Enabled;

    public static bool IsPublishInstrumented => Source.HasListeners() || NotificationDuration.Enabled;

    /// <summary>Starts an internal span tagged with its operation and the operation's type; null when not sampled.</summary>
    public static Activity? StartActivity(string spanName, string operation, string typeTag, string typeName)
    {
        var activity = Source.StartActivity(spanName, ActivityKind.Internal);
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag(OperationTag, operation);
            activity.SetTag(typeTag, typeName);
        }

        return activity;
    }

    /// <summary>
    /// <see cref="Canceled"/> when <paramref name="exception"/> is a cancellation the caller asked for, otherwise
    /// <see cref="Error"/>.
    /// </summary>
    public static string Classify(Exception exception, CancellationToken cancellationToken)
        => exception is OperationCanceledException && cancellationToken.IsCancellationRequested ? Canceled : Error;

    /// <summary>
    /// Ends an operation: sets the outcome (and error details) on the span, stops it, and records the duration
    /// since <paramref name="startTimestamp"/> on <paramref name="duration"/>.
    /// </summary>
    public static void Complete(Activity? activity, Histogram<double> duration, TimeProvider timeProvider, long startTimestamp,
        string typeTag, string typeName, string outcome, Exception? exception)
    {
        var errorType = outcome == Error ? exception!.GetType().FullName : null;

        if (activity is not null)
        {
            if (activity.IsAllDataRequested)
            {
                activity.SetTag(OutcomeTag, outcome);
                if (errorType is not null)
                {
                    activity.SetTag(ErrorTypeTag, errorType);
                    activity.AddException(exception!);
                }
            }

            if (errorType is not null)
                activity.SetStatus(ActivityStatusCode.Error, exception!.Message);

            activity.Dispose();
        }

        if (!duration.Enabled)
            return;

        var tags = new TagList { { typeTag, typeName }, { OutcomeTag, outcome } };
        if (errorType is not null)
            tags.Add(ErrorTypeTag, errorType);
        duration.Record(timeProvider.GetElapsedTime(startTimestamp).TotalSeconds, tags);
    }

    public static void RecordRetry(string requestType, string operation) => Add(RetryAttempts, requestType, operation);

    public static void RecordRejection(string requestType, string operation) => Add(CircuitBreakerRejections, requestType, operation);

    public static void RecordTimeout(string requestType, string operation) => Add(Timeouts, requestType, operation);

    public static void RecordTransition(string? requestType, string operation, CircuitState state)
    {
        // A state created outside the behaviors (public constructor) has no request type to report.
        if (requestType is null || !CircuitBreakerTransitions.Enabled)
            return;

        var stateName = state switch
        {
            CircuitState.Open => "open",
            CircuitState.HalfOpen => "half_open",
            _ => "closed"
        };
        CircuitBreakerTransitions.Add(1,
            new KeyValuePair<string, object?>(RequestTypeTag, requestType),
            new KeyValuePair<string, object?>(OperationTag, operation),
            new KeyValuePair<string, object?>(CircuitStateTag, stateName));
    }

    private static void Add(Counter<long> counter, string requestType, string operation)
    {
        if (counter.Enabled)
            counter.Add(1, new KeyValuePair<string, object?>(RequestTypeTag, requestType),
                new KeyValuePair<string, object?>(OperationTag, operation));
    }

    /// <summary>
    /// Readable, assembly-free type name: <c>Namespace.Outer+Name&lt;Arg&gt;</c> (full) or <c>Name&lt;Arg&gt;</c>
    /// (short). Generic arguments use the same form.
    /// </summary>
    public static string FormatTypeName(Type type, bool full)
    {
        if (!type.IsGenericType)
            return full ? type.FullName ?? type.Name : type.Name;

        // A closed generic's FullName ends with its assembly-qualified arguments ("[[...]]"); its name with "`arity".
        var name = full ? type.GetGenericTypeDefinition().FullName! : type.Name;
        // Strip the arity suffix unless it belongs to a generic declaring type ("Outer`1+Inner").
        var arity = name.LastIndexOf('`');
        if (arity > name.LastIndexOf('+')) name = name[..arity];
        var builder = new StringBuilder(name).Append('<');
        var arguments = type.GetGenericArguments();
        for (var i = 0; i < arguments.Length; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append(FormatTypeName(arguments[i], full));
        }

        return builder.Append('>').ToString();
    }
}

/// <summary>Telemetry names of <typeparamref name="T"/>, computed once per type.</summary>
internal static class TelemetryNames<T>
{
    /// <summary>Namespace-qualified name, used as tag value.</summary>
    public static readonly string TypeName = MediatorInstrumentation.FormatTypeName(typeof(T), full: true);

    private static readonly string ShortName = MediatorInstrumentation.FormatTypeName(typeof(T), full: false);

    public static readonly string SendSpan = MediatorInstrumentation.Send + " " + ShortName;

    public static readonly string StreamSpan = MediatorInstrumentation.Stream + " " + ShortName;

    public static readonly string PublishSpan = MediatorInstrumentation.Publish + " " + ShortName;
}
