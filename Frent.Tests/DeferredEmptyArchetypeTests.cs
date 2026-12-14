using Frent.Core;
using Frent.Systems;
using Frent.Tests.SparseComponents;

namespace Frent.Tests;

internal sealed class DeferredEmptyArchetypeTests
{
    [Test]
    public void ImmediateCreationPreservesPendingSparseRows([Values] bool reserve, [Values] bool buffered)
    {
        var world = new World();
        var seed = world.Create();
        var trigger = world.Create(true);
        if (reserve) world.EnsureCapacity(seed.Type, 8);
        var buffer = new CommandBuffer(world);
        Entity sparse = default, immediate = default;

        world.Query<bool>().Delegate<bool>((ref bool _) =>
        {
            sparse = world.Create(new SimpleSparseComponent(31));
            immediate = buffered ? buffer.Entity().With(42).End() : world.Create();
        });

        AssertRows(world, seed, trigger, sparse, immediate);
        Assert.That(sparse.Get<SimpleSparseComponent>().Value, Is.EqualTo(31));
        List<Entity> matches = [];
        foreach (var e in world.CreateQuery().With<SimpleSparseComponent>().Build().EnumerateWithEntities())
            matches.Add(e);
        Assert.That(matches, Is.EqualTo(new[] { sparse }));
        if (buffered)
        {
            Assert.That(buffer.Playback(), Is.True);
            Assert.That(immediate.Get<int>(), Is.EqualTo(42));
            AssertRows(world, seed, trigger, sparse, immediate);
        }
        world.Dispose();
    }

    [Test]
    public void ClearPreservesPendingCloneAndDoesNotCopyRetiredSparseBits()
    {
        var world = new World();
        var seed = world.Create();
        var trigger = world.Create(true);
        var buffer = new CommandBuffer(world);
        var placeholder = buffer.Entity().End();
        placeholder.Add(new SimpleSparseComponent(7));
        Entity clone = default;

        world.Query<bool>().Delegate<bool>((ref bool _) =>
        {
            clone = seed.Clone();
            buffer.Clear();
        });

        AssertRows(world, seed, trigger, clone);
        Assert.That(placeholder.IsAlive, Is.False);
        foreach (var e in world.CreateQuery().With<SimpleSparseComponent>().Build().EnumerateWithEntities())
            Assert.Fail($"Unexpected sparse match: {e}");
        world.Dispose();
    }

    static void AssertRows(World world, params Entity[] expected)
    {
        List<Entity> actual = [];
        foreach (var e in world.CreateQuery().Build().EnumerateWithEntities())
            actual.Add(e);
        Assert.That(actual, Is.EquivalentTo(expected));
        Assert.That(world.EntityCount, Is.EqualTo(expected.Length));
    }
}
