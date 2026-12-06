using System.Threading.Tasks.Sources;

namespace FS.Mediator.Tests.Streaming;

/// <summary>What a <see cref="GatedUpstream"/> does when it is asked for its n-th item (1-based).</summary>
internal enum UpstreamStep
{
    /// <summary>Yields n at once (synchronously).</summary>
    Yield,

    /// <summary>Stays pending until the test releases it (with n or a failure) or the token is cancelled.</summary>
    Gate,

    /// <summary>Completes the stream.</summary>
    End
}

/// <summary>
/// Upstream stream for pull-driven tests: it counts how many items it has been asked for and holds selected requests
/// at a gate, so a test knows exactly where the behavior's producer is without polling or clocks.
/// <para>
/// <see cref="AskedAsync"/> completes once the producer awaits gated request n (its continuation is registered).
/// <see cref="ReleaseAsync"/> then completes that request and runs the producer's continuation synchronously, so when
/// it returns the producer has gone as far as it can on its own: it is parked again, either on the next gate or on
/// handing an item to a consumer that is not reading. Counting <see cref="Requested"/> at that point is therefore
/// exact.
/// </para>
/// </summary>
internal sealed class GatedUpstream(Func<int, UpstreamStep> script)
{
    private readonly Func<int, UpstreamStep> _script = script;
    private readonly object _gate = new();
    private readonly Dictionary<int, TaskCompletionSource> _asked = [];
    private readonly Dictionary<int, PendingRequest> _pending = [];
    private int _requested;

    /// <summary>How many times the upstream has been asked for an item (MoveNextAsync calls, including the end).</summary>
    public int Requested => Volatile.Read(ref _requested);

    /// <summary>Completes when the enumerator is disposed (the producer stopped reading the upstream).</summary>
    public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IAsyncEnumerable<int> Stream(CancellationToken cancellationToken) => new Enumerable(this, cancellationToken);

    /// <summary>Completes once the producer is awaiting gated request <paramref name="n"/>.</summary>
    public Task AskedAsync(int n) => Asked(n).Task.WaitAsync(TestContext.Current.CancellationToken);

    /// <summary>
    /// Completes gated request <paramref name="n"/> with item n (or <paramref name="failure"/>) and returns once the
    /// producer's continuation has run synchronously up to its next suspension.
    /// </summary>
    public Task ReleaseAsync(int n, Exception? failure = null)
    {
        PendingRequest pending;
        lock (_gate) pending = _pending[n];
        // A pool thread without a synchronization context, so the continuation runs inline right here
        return Task.Run(() => pending.Complete(failure));
    }

    private TaskCompletionSource Asked(int n)
    {
        lock (_gate)
        {
            if (!_asked.TryGetValue(n, out var signal))
                _asked[n] = signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return signal;
        }
    }

    private sealed class Enumerable(GatedUpstream owner, CancellationToken cancellationToken) : IAsyncEnumerable<int>
    {
        public IAsyncEnumerator<int> GetAsyncEnumerator(CancellationToken token = default) => new Enumerator(owner, cancellationToken);
    }

    private sealed class Enumerator(GatedUpstream owner, CancellationToken cancellationToken) : IAsyncEnumerator<int>
    {
        public int Current { get; private set; }

        public ValueTask<bool> MoveNextAsync()
        {
            var n = Interlocked.Increment(ref owner._requested);
            switch (owner._script(n))
            {
                case UpstreamStep.Yield:
                    Current = n;
                    return ValueTask.FromResult(true);
                case UpstreamStep.End:
                    return ValueTask.FromResult(false);
                default:
                    var pending = new PendingRequest(owner.Asked(n), cancellationToken, () => Current = n);
                    lock (owner._gate) owner._pending[n] = pending;
                    return pending.AsValueTask();
            }
        }

        public ValueTask DisposeAsync()
        {
            owner.Disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A gated request: signals when awaited, completes inline when released or cancelled.</summary>
    private sealed class PendingRequest : IValueTaskSource<bool>
    {
        private readonly TaskCompletionSource _asked;
        private readonly Action _onYield;
        private readonly CancellationTokenRegistration _registration;
        private ManualResetValueTaskSourceCore<bool> _core; // RunContinuationsAsynchronously = false: inline
        private int _completed;

        public PendingRequest(TaskCompletionSource asked, CancellationToken cancellationToken, Action onYield)
        {
            _asked = asked;
            _onYield = onYield;
            _registration = cancellationToken.Register(() => Complete(new OperationCanceledException(cancellationToken)));
        }

        public ValueTask<bool> AsValueTask() => new(this, _core.Version);

        public void Complete(Exception? failure)
        {
            if (Interlocked.Exchange(ref _completed, 1) != 0) return;
            _registration.Dispose();
            if (failure is null)
            {
                _onYield();
                _core.SetResult(true);
            }
            else
            {
                _core.SetException(failure);
            }
        }

        public bool GetResult(short token) => _core.GetResult(token);

        public ValueTaskSourceStatus GetStatus(short token) => _core.GetStatus(token);

        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        {
            _core.OnCompleted(continuation, state, token, flags);
            _asked.TrySetResult();
        }
    }
}
