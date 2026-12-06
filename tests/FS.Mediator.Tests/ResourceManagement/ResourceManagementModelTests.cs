using FS.Mediator.Features.ResourceManagement.Core;
using System.Reflection;
using FS.Mediator.Features.ResourceManagement.Models;
using FS.Mediator.Features.ResourceManagement.Models.Options;

namespace FS.Mediator.Tests.ResourceManagement;

public class ResourceManagementModelTests
{
    [Fact]
    public void Pressure_context_takes_its_default_timestamp_from_the_given_clock()
    {
        var time = new TestTimeProvider();

        var context = new ResourcePressureContext(time);

        Assert.Equal(time.Start.UtcDateTime, context.PressureDetectedAt);
        Assert.Empty(context.Properties);
    }

    [Fact]
    public void Pressure_context_defaults_to_the_system_clock()
    {
        var before = DateTime.UtcNow;
        var context = new ResourcePressureContext();
        var after = DateTime.UtcNow;

        Assert.InRange(context.PressureDetectedAt, before, after);
    }

    [Fact]
    public void Pressure_context_rejects_a_null_clock()
    {
        Assert.Throws<ArgumentNullException>("timeProvider", () => new ResourcePressureContext(null!));
    }

    [Fact]
    public void System_garbage_collector_delegates_cheap_reads_to_the_runtime()
    {
        // Only the cheap members are exercised: Collect and WaitForPendingFinalizers are thin passthroughs (excluded
        // from coverage) whose cost would make this test's duration depend on the process heap.
        var gc = SystemGarbageCollector.Instance;

        Assert.Equal(GC.MaxGeneration, gc.MaxGeneration);
        Assert.True(gc.GetTotalMemory(false) >= 0);

        var before = GC.CollectionCount(0);
        var observed = gc.CollectionCount(0);
        Assert.InRange(observed, before, GC.CollectionCount(0));
    }

    [Theory]
    [InlineData("MaxTrackedDisposableResources")]
    [InlineData("EnableDisposableResourceTracking")]
    public void Disposable_tracking_options_are_gone(string property)
    {
        // Neither behavior ever tracked disposables; the settings had no effect and were removed in 11.0.
        Assert.Null(typeof(ResourceManagementOptions).GetProperty(property));
    }
}
