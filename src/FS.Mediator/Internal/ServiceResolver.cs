using FS.Mediator.Features.RequestHandling.Implementation;

namespace FS.Mediator.Internal;

/// <summary>
/// Resolves every registration of a service through the mediator's factory delegates.
/// </summary>
internal static class ServiceResolver
{
    /// <summary>
    /// Returns all registrations of <typeparamref name="T"/> in registration order.
    /// </summary>
    /// <remarks>
    /// The single-service factory is asked for <see cref="IEnumerable{T}"/> first: the container builds the array from
    /// its compiled call site, whereas <c>GetServices(Type)</c> closes <c>IEnumerable&lt;&gt;</c> over the type with
    /// <c>MakeGenericType</c> on every call. Factories that cannot resolve <see cref="IEnumerable{T}"/> (they return
    /// null) fall back to the collection factory.
    /// </remarks>
    public static T[] GetAll<T>(ServiceFactory serviceFactory, ServiceFactoryCollection serviceFactoryCollection)
    {
        var resolved = serviceFactory(typeof(IEnumerable<T>));
        if (resolved is T[] array)
            return array;
        if (resolved is IEnumerable<T> sequence)
            return sequence.ToArray();

        var all = serviceFactoryCollection(typeof(T));
        return all as T[] ?? all.Cast<T>().ToArray();
    }
}
