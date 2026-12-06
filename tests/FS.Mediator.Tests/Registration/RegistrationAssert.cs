using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.StreamHandling.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.Registration;

/// <summary>Assertions over raw <see cref="ServiceDescriptor"/>s; nothing is resolved.</summary>
internal static class RegistrationAssert
{
    /// <summary>Asserts exactly one singleton instance of <typeparamref name="TOptions"/> and returns it.</summary>
    public static TOptions SingleOptions<TOptions>(IServiceCollection services) where TOptions : class
    {
        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(TOptions));
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        return Assert.IsType<TOptions>(descriptor.ImplementationInstance);
    }

    public static void PipelineBehavior(IServiceCollection services, Type behaviorType)
        => Transient(services, typeof(IPipelineBehavior<,>), behaviorType);

    public static void StreamBehavior(IServiceCollection services, Type behaviorType)
        => Transient(services, typeof(IStreamPipelineBehavior<,>), behaviorType);

    /// <summary>Streaming behavior implementation types in registration order.</summary>
    public static Type?[] StreamBehaviors(IServiceCollection services)
        => services.Where(d => d.ServiceType == typeof(IStreamPipelineBehavior<,>)).Select(d => d.ImplementationType).ToArray();

    private static void Transient(IServiceCollection services, Type serviceType, Type behaviorType)
    {
        var descriptor = Assert.Single(services, d => d.ServiceType == serviceType && d.ImplementationType == behaviorType);
        Assert.Equal(ServiceLifetime.Transient, descriptor.Lifetime);
    }
}
