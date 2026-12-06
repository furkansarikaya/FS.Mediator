using System.Diagnostics;
using System.Diagnostics.Metrics;
using FS.Mediator.Features.Telemetry;

namespace FS.Mediator.Tests.Telemetry;

/// <summary>A measurement recorded by an FS.Mediator instrument.</summary>
public sealed record CapturedMeasurement(string Instrument, string? Unit, double Value, IReadOnlyDictionary<string, object?> Tags);

/// <summary>
/// Listens to the FS.Mediator <see cref="ActivitySource"/> and <see cref="Meter"/> for the given request or notification
/// types only. Listeners are process-global and tests run in parallel, so every capture samples just the spans of its own
/// types (others get <see cref="ActivitySamplingResult.None"/>, as if nobody listened) and keeps only measurements tagged
/// with its own types.
/// </summary>
public sealed class TelemetryCapture : IDisposable
{
    private readonly HashSet<string> _shortNames;
    private readonly HashSet<string> _fullNames;
    private readonly ActivityListener _activityListener;
    private readonly MeterListener _meterListener;
    private readonly List<Activity> _activities = [];
    private readonly List<CapturedMeasurement> _measurements = [];

    /// <summary>Captures the telemetry of non-generic <paramref name="types"/>.</summary>
    public TelemetryCapture(params Type[] types)
        : this(types.Select(t => (t.Name, t.FullName!)).ToArray())
    {
    }

    /// <summary>Captures by explicit names: the short name used in span names and the full name used in tags.</summary>
    public TelemetryCapture(params (string ShortName, string FullName)[] names)
    {
        _shortNames = names.Select(n => n.ShortName).ToHashSet();
        _fullNames = names.Select(n => n.FullName).ToHashSet();

        _activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MediatorTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                IsOwnSpan(options.Name) ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name != MediatorTelemetry.ActivitySourceName || !IsOwnSpan(activity.DisplayName)) return;
                lock (_activities) _activities.Add(activity);
            }
        };
        ActivitySource.AddActivityListener(_activityListener);

        _meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == MediatorTelemetry.MeterName) listener.EnableMeasurementEvents(instrument);
            }
        };
        _meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        _meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _meterListener.Start();
    }

    /// <summary>Spans of the captured types that have ended.</summary>
    public IReadOnlyList<Activity> Activities
    {
        get { lock (_activities) return _activities.ToArray(); }
    }

    public IReadOnlyList<CapturedMeasurement> Measurements
    {
        get { lock (_measurements) return _measurements.ToArray(); }
    }

    public IReadOnlyList<CapturedMeasurement> MeasurementsOf(string instrument)
        => Measurements.Where(m => m.Instrument == instrument).ToArray();

    /// <summary>The single ended span; fails if there is none or more than one.</summary>
    public Activity Single() => Assert.Single(Activities);

    public void Dispose()
    {
        _activityListener.Dispose();
        _meterListener.Dispose();
    }

    private bool IsOwnSpan(string spanName)
    {
        var space = spanName.IndexOf(' ');
        return space > 0 && _shortNames.Contains(spanName[(space + 1)..]);
    }

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var tagMap = new Dictionary<string, object?>();
        foreach (var tag in tags) tagMap[tag.Key] = tag.Value;

        var own = tagMap.TryGetValue("fs.mediator.request.type", out var type) || tagMap.TryGetValue("fs.mediator.notification.type", out type);
        if (!own || type is not string typeName || !_fullNames.Contains(typeName)) return;

        lock (_measurements) _measurements.Add(new CapturedMeasurement(instrument.Name, instrument.Unit, value, tagMap));
    }
}
