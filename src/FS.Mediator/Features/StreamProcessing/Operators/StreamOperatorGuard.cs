namespace FS.Mediator.Features.StreamProcessing.Operators;

/// <summary>Argument checks shared by the stream processing operators.</summary>
internal static class StreamOperatorGuard
{
    // Largest delay a timer accepts (uint.MaxValue - 1 milliseconds, about 49.7 days).
    private static readonly TimeSpan MaxTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1.0);

    /// <summary>Throws unless <paramref name="value"/> is a positive duration a timer can wait for.</summary>
    public static void ThrowIfNotTimerDuration(TimeSpan value, string paramName)
    {
        if (value <= TimeSpan.Zero || value > MaxTimerDuration)
            throw new ArgumentOutOfRangeException(paramName, value,
                $"Must be greater than zero and at most {MaxTimerDuration}.");
    }
}
