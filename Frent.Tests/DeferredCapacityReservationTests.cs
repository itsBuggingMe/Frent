using System.Diagnostics;
using Frent.Core;
using Frent.Systems;

namespace Frent.Tests;

internal sealed class DeferredCapacityReservationTests
{
    const string ChildKey = "FRENT_DEFERRED_CAPACITY_TEST_CHILD";
    const string ChildPassed = "FRENT_DEFERRED_CAPACITY_AFTER_SPILL: verified rows and disposed";

    [Test]
    public void ReserveBeforeFirstDeferredWritePreservesRows()
    {
        using var world = new World();
        Verify(world, false);
    }

    [Test]
    public void ReserveAfterFirstDeferredSpillPreservesRows()
    {
        if (Environment.GetEnvironmentVariable(ChildKey) == "1")
        {
            var world = new World();
            Verify(world, true);
            world.Dispose();
            TestContext.Progress.WriteLine(ChildPassed);
            return;
        }

        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("vstest");
        start.ArgumentList.Add(typeof(DeferredCapacityReservationTests).Assembly.Location);
        start.ArgumentList.Add($"--TestCaseFilter:FullyQualifiedName={typeof(DeferredCapacityReservationTests).FullName}.{nameof(ReserveAfterFirstDeferredSpillPreservesRows)}");
        start.ArgumentList.Add("--Logger:console;verbosity=detailed");
        start.Environment[ChildKey] = "1";
        using var child = Process.Start(start) ?? throw new InvalidOperationException("The isolated VSTest host did not start.");
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(60_000))
        {
            child.Kill(entireProcessTree: true);
            Assert.Fail("The isolated deferred-capacity test did not finish.");
        }

        var output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        Assert.That(child.ExitCode, Is.Zero, output);
        Assert.That(output, Does.Contain(ChildPassed));
    }

    static void Verify(World world, bool afterSpill)
    {
        var seed = world.Create(17);
        world.Create(true);
        var type = EntityType.EntityTypeOf([Component<int>.ID], []);
        Assert.That(world.EntityTable[seed.EntityID].Archetype.EntityIDArray.Length, Is.EqualTo(1));
        Entity first = default, second = default;

        world.Query<bool>().Delegate<bool>((ref bool _) =>
        {
            if (!afterSpill) world.EnsureCapacity(type, 8);
            first = world.Create(31);
            if (afterSpill) world.EnsureCapacity(type, 8);
            second = world.Create(32);
        });

        List<int> values = [];
        world.Query<int>().Delegate<int>((ref int value) => values.Add(value));
        Assert.That(values, Is.EqualTo(new[] { 17, 31, 32 }), "Published int rows after same-archetype reservation");
        Assert.That(seed.Get<int>(), Is.EqualTo(17));
        Assert.That(first.Get<int>(), Is.EqualTo(31));
        Assert.That(second.Get<int>(), Is.EqualTo(32));
    }
}
