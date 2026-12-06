using System.Reflection;

namespace FS.Mediator.Internal;

/// <summary>
/// Invokes methods resolved at runtime without wrapping thrown exceptions in
/// <see cref="TargetInvocationException"/>, so callers and pipeline behaviors
/// (retry, circuit breaker, exception handling) see the original exception type.
/// </summary>
internal static class ReflectionInvoker
{
    public static object? InvokeUnwrapped(this MethodInfo method, object? target, object?[] arguments)
        => method.Invoke(target, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null);
}
