using FS.Mediator.Extensions;
using FS.Mediator.Features.ExceptionHandling.Models.Options;
using FS.Mediator.Features.ResourceManagement.Models.Options;
using FS.Mediator.Features.Timeout.Exceptions;
using FS.Mediator.Features.Timeout.Models.Options;
using Microsoft.Extensions.DependencyInjection;

namespace FS.Mediator.Tests.Registration;

/// <summary>
/// Regression: request and streaming variants of Timeout, ResourceManagement and ExceptionHandling used the same
/// options type, so registering both made the last registration win for both behaviors.
/// </summary>
public class IndependentOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<bool> RequestFirst => new() { true, false };

    [Theory]
    [MemberData(nameof(RequestFirst))]
    public void Timeout_request_and_streaming_options_are_independent(bool requestFirst)
    {
        var services = new ServiceCollection();
        Action register = () => services.AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(5));
        Action registerStreaming = () => services.AddStreamingTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromMinutes(10));
        RegisterInOrder(requestFirst, register, registerStreaming);

        using var provider = services.BuildServiceProvider();
        Assert.Equal(TimeSpan.FromSeconds(5), provider.GetRequiredService<TimeoutOptions>().DefaultTimeout);
        Assert.Equal(TimeSpan.FromMinutes(10), provider.GetRequiredService<StreamingTimeoutOptions>().DefaultTimeout);
    }

    [Theory]
    [MemberData(nameof(RequestFirst))]
    public void ResourceManagement_request_and_streaming_options_are_independent(bool requestFirst)
    {
        var services = new ServiceCollection();
        Action register = () => services.AddResourceManagementBehavior(o => o.MaxMemoryThresholdBytes = 111);
        Action registerStreaming = () => services.AddStreamingResourceManagementBehavior(o => o.MaxMemoryThresholdBytes = 222);
        RegisterInOrder(requestFirst, register, registerStreaming);

        using var provider = services.BuildServiceProvider();
        Assert.Equal(111, provider.GetRequiredService<ResourceManagementOptions>().MaxMemoryThresholdBytes);
        Assert.Equal(222, provider.GetRequiredService<StreamingResourceManagementOptions>().MaxMemoryThresholdBytes);
    }

    [Theory]
    [MemberData(nameof(RequestFirst))]
    public void ExceptionHandling_request_and_streaming_options_are_independent(bool requestFirst)
    {
        var services = new ServiceCollection();
        Action register = () => services.AddExceptionHandlingBehavior(o => o.RethrowUnhandledExceptions = true);
        Action registerStreaming = () => services.AddStreamingExceptionHandlingBehavior(o => o.RethrowUnhandledExceptions = false);
        RegisterInOrder(requestFirst, register, registerStreaming);

        using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredService<ExceptionHandlingOptions>().RethrowUnhandledExceptions);
        Assert.False(provider.GetRequiredService<StreamingExceptionHandlingOptions>().RethrowUnhandledExceptions);
    }

    [Fact]
    public async Task Request_timeout_is_not_overridden_by_a_later_streaming_timeout_registration()
    {
        var host = TestHost.Build(s => s
            .AddTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromSeconds(5))
            .AddStreamingTimeoutBehavior(o => o.DefaultTimeout = TimeSpan.FromMinutes(10)));

        var send = host.Mediator.SendAsync(new SlowRequest(TimeSpan.FromMinutes(1)), Ct);
        await host.Time.WaitForTimersAsync(2); // request timeout timer + handler delay
        host.Time.Advance(TimeSpan.FromSeconds(5));
        // If the request wrongly used the streaming timeout, let the handler finish so the test fails
        // with an assertion instead of hanging.
        host.Time.Advance(TimeSpan.FromMinutes(1));

        var ex = await Assert.ThrowsAsync<MediatorTimeoutException>(() => send);
        Assert.Equal(TimeSpan.FromSeconds(5), ex.ConfiguredTimeout);
    }

    private static void RegisterInOrder(bool requestFirst, Action request, Action streaming)
    {
        if (requestFirst) { request(); streaming(); }
        else { streaming(); request(); }
    }
}
