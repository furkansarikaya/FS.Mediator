using System.Runtime.CompilerServices;
using FS.Mediator.Features.ExceptionHandling.Models;

namespace FS.Mediator.Features.ExceptionHandling.Core;

/// <summary>
/// Calls an <see cref="IExceptionHandler{TRequest, TResponse, TException}"/> whose exception type is only known at
/// runtime. Invokers are created with reflection once per exception type and cached; invoking one is a plain
/// interface call.
/// </summary>
internal abstract class ExceptionHandlerInvoker<TRequest, TResponse>
{
    // Weak keys: an exception type from a collectible AssemblyLoadContext must not be kept loaded by this cache.
    private static readonly ConditionalWeakTable<Type, ExceptionHandlerInvoker<TRequest, TResponse>[]> Chains = new();

    /// <summary>The closed handler service type, <c>IExceptionHandler&lt;TRequest, TResponse, TException&gt;</c>.</summary>
    public abstract Type HandlerType { get; }

    public abstract Task InvokeAsync(object handler, ExceptionHandlingContext<TRequest, TResponse> context,
        Exception exception, CancellationToken cancellationToken);

    /// <summary>
    /// The invokers for <paramref name="exceptionType"/> and each of its base types up to <see cref="Exception"/>,
    /// most specific first: the order in which handlers are looked up.
    /// </summary>
    public static ExceptionHandlerInvoker<TRequest, TResponse>[] ChainFor(Type exceptionType)
        => Chains.TryGetValue(exceptionType, out var chain) ? chain : Chains.GetOrAdd(exceptionType, BuildChain(exceptionType));

    private static ExceptionHandlerInvoker<TRequest, TResponse>[] BuildChain(Type exceptionType)
    {
        var chain = new List<ExceptionHandlerInvoker<TRequest, TResponse>>();
        for (var type = exceptionType; type != typeof(object); type = type.BaseType!)
        {
            var invokerType = typeof(ExceptionHandlerInvoker<,,>).MakeGenericType(typeof(TRequest), typeof(TResponse), type);
            chain.Add((ExceptionHandlerInvoker<TRequest, TResponse>)Activator.CreateInstance(invokerType)!);
        }

        return chain.ToArray();
    }
}

internal sealed class ExceptionHandlerInvoker<TRequest, TResponse, TException> : ExceptionHandlerInvoker<TRequest, TResponse>
    where TException : Exception
{
    public override Type HandlerType => typeof(IExceptionHandler<TRequest, TResponse, TException>);

    public override Task InvokeAsync(object handler, ExceptionHandlingContext<TRequest, TResponse> context,
        Exception exception, CancellationToken cancellationToken)
        => ((IExceptionHandler<TRequest, TResponse, TException>)handler).HandleAsync(context, (TException)exception, cancellationToken);
}
