using System.Runtime.CompilerServices;

namespace FS.Mediator.Internal;

/// <summary>
/// Checks used by the options classes' internal <c>Validate()</c> methods. Each check throws an
/// <see cref="ArgumentOutOfRangeException"/> (or <see cref="ArgumentNullException"/> for a missing delegate) whose
/// parameter name is the option's property name, so the message points at the setting to fix.
/// </summary>
internal static class OptionGuard
{
    /// <summary>
    /// The longest delay a timer or <see cref="CancellationTokenSource"/> accepts (<c>uint.MaxValue - 1</c> ms, about
    /// 49.7 days). Longer values make <c>Task.Delay</c> and <c>CancelAfter</c> throw at the moment they are used.
    /// </summary>
    public static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>
    /// Null-checks <paramref name="options"/>, runs <paramref name="validate"/> on it and returns it, so behaviors with
    /// primary constructors can validate their options in a field initializer.
    /// </summary>
    public static T Validated<T>(T? options, Action<T> validate,
        [CallerArgumentExpression(nameof(options))] string? paramName = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(options, paramName);
        validate(options);
        return options;
    }

    /// <summary>Throws unless <paramref name="value"/> is at least <paramref name="minimum"/>.</summary>
    public static void AtLeast(long value, long minimum, string name, string message)
    {
        if (value < minimum) throw new ArgumentOutOfRangeException(name, value, message);
    }

    /// <summary>Throws when <paramref name="value"/> is negative or NaN.</summary>
    public static void NotNegative(double value, string name, string message)
    {
        if (!(value >= 0)) throw new ArgumentOutOfRangeException(name, value, message);
    }

    /// <summary>Throws when <paramref name="value"/> is negative.</summary>
    public static void NotNegative(TimeSpan value, string name, string message)
    {
        if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(name, value, message);
    }

    /// <summary>Throws unless <paramref name="value"/> is greater than zero.</summary>
    public static void Positive(TimeSpan value, string name, string message)
    {
        if (value <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(name, value, message);
    }

    /// <summary>Throws <see cref="ArgumentNullException"/> when a required delegate option is null.</summary>
    public static void NotNull(object? value, string name, string message)
    {
        if (value is null) throw new ArgumentNullException(name, message);
    }
}
