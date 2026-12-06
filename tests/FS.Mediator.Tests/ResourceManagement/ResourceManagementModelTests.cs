using FS.Mediator.Features.ResourceManagement.Core;
using FS.Mediator.Features.ResourceManagement.Models;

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
    public void System_garbage_collector_delegates_to_the_runtime()
    {
        // Only delegation is checked: no assertion depends on how much memory the process uses
        var gc = SystemGarbageCollector.Instance;

        Assert.Equal(GC.MaxGeneration, gc.MaxGeneration);
        Assert.True(gc.GetTotalMemory(false) >= 0);

        var before = GC.CollectionCount(0);
        var observed = gc.CollectionCount(0);
        Assert.InRange(observed, before, GC.CollectionCount(0));

        // Induced blocking collections always increment the collection count of the collected generations
        var gen0 = GC.CollectionCount(0);
        gc.Collect(0, GCCollectionMode.Forced, blocking: true);
        Assert.True(GC.CollectionCount(0) > gen0);

        var gen2 = GC.CollectionCount(2);
        gc.Collect();
        gc.WaitForPendingFinalizers();
        Assert.True(GC.CollectionCount(2) > gen2);
    }
}
