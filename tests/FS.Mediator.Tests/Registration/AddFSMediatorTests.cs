using FS.Mediator.Extensions;
using FS.Mediator.Features.ExceptionHandling.Core;
using FS.Mediator.Features.NotificationHandling.Core;
using FS.Mediator.Features.Processing.Core;
using FS.Mediator.Features.RequestHandling.Core;
using FS.Mediator.Features.RequestHandling.Implementation;
using FS.Mediator.Features.RequestHandling.Interceptors;
using FS.Mediator.Features.StreamHandling.Core;
using FS.Mediator.Features.Validation.Core;
using FS.Mediator.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.Registration;

public class AddFSMediatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IServiceCollection ScanTestAssembly() => new ServiceCollection().AddFSMediator(typeof(AddFSMediatorTests).Assembly);

    [Fact]
    public void Registers_core_services_as_scoped()
    {
        var services = ScanTestAssembly();

        var mediator = Assert.Single(services, d => d.ServiceType == typeof(IMediator));
        Assert.Equal(typeof(Features.RequestHandling.Implementation.Mediator), mediator.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, mediator.Lifetime);

        var factory = Assert.Single(services, d => d.ServiceType == typeof(ServiceFactory));
        Assert.Equal(ServiceLifetime.Scoped, factory.Lifetime);
        Assert.NotNull(factory.ImplementationFactory);

        var collection = Assert.Single(services, d => d.ServiceType == typeof(ServiceFactoryCollection));
        Assert.Equal(ServiceLifetime.Scoped, collection.Lifetime);
        Assert.NotNull(collection.ImplementationFactory);
    }

    [Fact]
    public void Calling_twice_keeps_a_single_registration_of_core_services()
    {
        var services = ScanTestAssembly().AddFSMediator(typeof(AddFSMediatorTests).Assembly);

        Assert.Single(services, d => d.ServiceType == typeof(IMediator));
        Assert.Single(services, d => d.ServiceType == typeof(ServiceFactory));
        Assert.Single(services, d => d.ServiceType == typeof(ServiceFactoryCollection));
    }

    [Fact]
    public void Core_service_factories_resolve_through_the_container()
    {
        using var provider = ScanTestAssembly().AddSingleton<RegScanCounter>().BuildServiceProvider();
        using var scope = provider.CreateScope();

        var single = scope.ServiceProvider.GetRequiredService<ServiceFactory>();
        var many = scope.ServiceProvider.GetRequiredService<ServiceFactoryCollection>();

        Assert.Same(provider.GetRequiredService<RegScanCounter>(), single(typeof(RegScanCounter)));
        var handlers = many(typeof(INotificationHandler<RegScanNotification>));
        Assert.IsType<RegScanMultiRoleHandler>(Assert.Single(handlers));
        Assert.Empty(many(typeof(INotificationHandler<RegScanNotificationWithoutHandlers>)));
    }

    [Fact]
    public void Without_assemblies_scans_the_calling_assembly()
    {
        var services = new ServiceCollection().AddFSMediator();

        var handler = Assert.Single(services, d => d.ServiceType == typeof(IRequestHandler<RegScanRequest, string>));
        Assert.Equal(typeof(RegScanMultiRoleHandler), handler.ImplementationType);
    }

    [Fact]
    public void Returns_the_same_collection_for_chaining()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddFSMediator(typeof(AddFSMediatorTests).Assembly));
    }

    [Fact]
    public void Registers_a_class_under_every_handler_interface_it_implements()
    {
        var services = ScanTestAssembly();

        var registered = services.Where(d => d.ImplementationType == typeof(RegScanMultiRoleHandler)).ToList();

        Assert.Equal(
            new[]
            {
                typeof(INotificationHandler<RegScanNotification>),
                typeof(IRequestHandler<RegScanRequest, string>),
                typeof(IStreamRequestHandler<RegScanStream, int>),
            },
            registered.Select(d => d.ServiceType).OrderBy(t => t.FullName));
        Assert.All(registered, d => Assert.Equal(ServiceLifetime.Scoped, d.Lifetime));
    }

    [Fact]
    public void Skips_abstract_interface_struct_and_open_generic_types()
    {
        var services = ScanTestAssembly();

        var implementations = services.Select(d => d.ImplementationType).OfType<Type>().ToList();

        Assert.DoesNotContain(typeof(RegScanAbstractHandler), implementations);
        Assert.DoesNotContain(typeof(IRegScanHandlerContract), implementations);
        Assert.DoesNotContain(typeof(RegScanStructHandler), implementations);
        Assert.DoesNotContain(implementations, t => t.IsGenericTypeDefinition);
        Assert.DoesNotContain(implementations, t => t.IsAbstract || t.IsInterface || t.IsValueType);
    }

    [Fact]
    public async Task Open_generic_handlers_in_a_scanned_assembly_do_not_break_the_container()
    {
        // Regression: the scan used to register open generic classes against closed service types,
        // which made BuildServiceProvider throw for the whole application.
        var host = TestHost.Build(s => s.AddSingleton<RegScanCounter>());

        Assert.Equal("x", await host.Mediator.SendAsync(new RegScanRequest("x"), Ct));
        Assert.Equal([0, 1, 2], await host.Mediator.CreateStream(new RegScanStream(3), Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task Scanning_the_same_assembly_twice_does_not_duplicate_handlers()
    {
        // Regression: handlers were added with AddScoped, so a second scan registered every notification
        // handler, validator, processor and interceptor again and each ran twice.
        var host = TestHost.Build(s => s
            .AddSingleton<RegScanCounter>()
            .AddFSMediator(typeof(AddFSMediatorTests).Assembly));

        await host.Mediator.PublishAsync(new RegScanNotification(), Ct);

        Assert.Equal(1, host.Services.GetRequiredService<RegScanCounter>().Count);
    }

    [Fact]
    public void Scanning_twice_keeps_one_descriptor_per_service_and_implementation()
    {
        var services = ScanTestAssembly().AddFSMediator(typeof(AddFSMediatorTests).Assembly);

        var duplicates = services
            .Where(d => d.ImplementationType is not null)
            .GroupBy(d => (d.ServiceType, d.ImplementationType))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.Empty(duplicates);
    }

    [Fact]
    public async Task Registers_void_request_handlers_once_and_skips_open_generic_ones()
    {
        var services = ScanTestAssembly().AddFSMediator(typeof(AddFSMediatorTests).Assembly);

        AssertScoped(services, typeof(IRequestHandler<RegScanVoidRequest>), typeof(RegScanVoidRequestHandler));
        AssertScoped(services, typeof(INotificationHandler<RegScanVoidNotification>), typeof(RegScanVoidRequestHandler));
        Assert.Equal(2, services.Count(d => d.ImplementationType == typeof(RegScanVoidRequestHandler)));
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(RegScanOpenGenericVoidRequestHandler<>));

        var host = TestHost.Build(s => s.AddSingleton<RegScanCounter>());
        await host.Mediator.SendAsync(new RegScanVoidRequest(), Ct);
        Assert.Equal(1, host.Services.GetRequiredService<RegScanCounter>().Count);
    }

    [Fact]
    public void Registers_validators_for_each_validated_request()
    {
        var services = ScanTestAssembly();

        AssertScoped(services, typeof(IValidator<RegScanRequest>), typeof(RegScanValidator));
        AssertScoped(services, typeof(IValidator<RegScanOtherRequest>), typeof(RegScanValidator));
        Assert.Equal(2, services.Count(d => d.ImplementationType == typeof(RegScanValidator)));
    }

    [Fact]
    public void Registers_exception_handlers_for_each_exception_type()
    {
        var services = ScanTestAssembly();

        AssertScoped(services, typeof(IExceptionHandler<RegScanRequest, string, InvalidOperationException>), typeof(RegScanExceptionHandler));
        AssertScoped(services, typeof(IExceptionHandler<RegScanRequest, string, ArgumentException>), typeof(RegScanExceptionHandler));
        Assert.Equal(2, services.Count(d => d.ImplementationType == typeof(RegScanExceptionHandler)));
    }

    [Fact]
    public void Registers_pre_and_post_processors()
    {
        var services = ScanTestAssembly();

        AssertScoped(services, typeof(IRequestPreProcessor<RegScanRequest>), typeof(RegScanProcessor));
        AssertScoped(services, typeof(IRequestPostProcessor<RegScanRequest, string>), typeof(RegScanProcessor));
        Assert.Equal(2, services.Count(d => d.ImplementationType == typeof(RegScanProcessor)));
    }

    [Fact]
    public void Registers_typed_request_and_response_interceptors()
    {
        var services = ScanTestAssembly();

        AssertScoped(services, typeof(IRequestInterceptor<RegScanRequest, string>), typeof(RegScanInterceptor));
        AssertScoped(services, typeof(IResponseInterceptor<RegScanRequest, string>), typeof(RegScanInterceptor));
        Assert.Equal(2, services.Count(d => d.ImplementationType == typeof(RegScanInterceptor)));
        AssertScoped(services, typeof(IResponseInterceptor<RegScanOtherRequest, int>), typeof(RegScanResponseOnlyInterceptor));
        // Typed interceptors must not leak into the global interceptor registrations. (The test assembly does
        // contain unrelated global interceptors, so only these implementation types are checked.)
        Assert.DoesNotContain(services, d =>
            (d.ServiceType == typeof(IGlobalRequestInterceptor) || d.ServiceType == typeof(IGlobalResponseInterceptor)) &&
            (d.ImplementationType == typeof(RegScanInterceptor) || d.ImplementationType == typeof(RegScanResponseOnlyInterceptor)));
    }

    [Fact]
    public void Registers_global_interceptors_under_each_global_interface()
    {
        var services = new ServiceCollection().AddFSMediator(GlobalInterceptorAssembly.Instance);

        Assert.Equal(
            new[] { GlobalInterceptorAssembly.Both, GlobalInterceptorAssembly.RequestOnly },
            services.Where(d => d.ServiceType == typeof(IGlobalRequestInterceptor)).Select(d => d.ImplementationType).OrderBy(t => t!.FullName));
        Assert.Equal(
            new[] { GlobalInterceptorAssembly.Both, GlobalInterceptorAssembly.ResponseOnly },
            services.Where(d => d.ServiceType == typeof(IGlobalResponseInterceptor)).Select(d => d.ImplementationType).OrderBy(t => t!.FullName));
        Assert.All(services.Where(d => d.ServiceType.Name.StartsWith("IGlobal")), d => Assert.Equal(ServiceLifetime.Scoped, d.Lifetime));

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        Assert.Equal(2, scope.ServiceProvider.GetServices<IGlobalRequestInterceptor>().Count());
        Assert.Equal(2, scope.ServiceProvider.GetServices<IGlobalResponseInterceptor>().Count());
    }

    [Fact]
    public void Scans_every_given_assembly()
    {
        var services = new ServiceCollection().AddFSMediator(typeof(AddFSMediatorTests).Assembly, GlobalInterceptorAssembly.Instance);

        Assert.Contains(services, d => d.ImplementationType == typeof(RegScanMultiRoleHandler));
        Assert.Contains(services, d => d.ImplementationType == GlobalInterceptorAssembly.Both);
    }

    private static void AssertScoped(IServiceCollection services, Type serviceType, Type implementationType)
    {
        var descriptor = Assert.Single(services, d => d.ServiceType == serviceType && d.ImplementationType == implementationType);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }
}

public record RegScanNotificationWithoutHandlers : INotification;
