using Frent.Components;
using Frent.Core.Archetypes;
using Frent.Systems;

namespace Frent.Tests;

internal sealed class DeferredSpillRetentionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void DeferredSpillClearsTemporaryReferencesWithoutChangingPublishedRows(bool abort)
    {
        using World world = new();
        Payload seedValue = new();
        Entity seed = world.Create(seedValue, new Wrapped(seedValue), 17);
        world.Create(true);
        Archetype live = world.EntityTable[seed.EntityID].Archetype;
        Assert.That(live.EntityIDArray.Length, Is.EqualTo(1));
        Payload[] values = [new(), new(), new()];
        Entity[] rows = new Entity[values.Length];
        Archetype? temporary = null;
        int[] slots = new int[values.Length];
        void Spawn() => world.Query<bool>().Delegate<bool>((ref bool _) =>
        {
            for (int i = 0; i < values.Length; i++)
            {
                rows[i] = world.Create(values[i], new Wrapped(values[i]), 100 + i);
                var loc = world.EntityTable[rows[i].EntityID];
                temporary ??= loc.Archetype;
                Assert.That(loc.Archetype, Is.SameAs(temporary));
                Assert.That(loc.Archetype, Is.Not.SameAs(live));
                slots[i] = loc.Index;
            }
            if (abort) throw new CallbackAbort();
        });
        if (abort) Assert.Throws<CallbackAbort>(Spawn);
        else Spawn();

        Assert.That(slots, Is.EqualTo(new[] { 0, 1, 2 }));
        Assert.That(world.WorldArchetypeTable[live.ID.RawIndex].DeferredCreationArchetype, Is.SameAs(temporary));
        var classBuffer = (Payload[])temporary!.GetComponentStorage<Payload>().Buffer;
        var mixedBuffer = (Wrapped[])temporary.GetComponentStorage<Wrapped>().Buffer;
        var scalarBuffer = (int[])temporary.GetComponentStorage<int>().Buffer;
        Assert.That(classBuffer, Is.Not.SameAs(live.GetComponentStorage<Payload>().Buffer));
        Assert.That(mixedBuffer, Is.Not.SameAs(live.GetComponentStorage<Wrapped>().Buffer));
        Assert.That(scalarBuffer, Is.Not.SameAs(live.GetComponentStorage<int>().Buffer));
        Assert.That(seed.Get<Payload>(), Is.SameAs(seedValue));
        Assert.That(seed.Get<int>(), Is.EqualTo(17));
        for (int i = 0; i < rows.Length; i++)
        {
            var loc = world.EntityTable[rows[i].EntityID];
            Assert.That(loc.Archetype, Is.SameAs(live));
            Assert.That(loc.Index, Is.EqualTo(i + 1));
            Assert.That(rows[i].Get<Payload>(), Is.SameAs(values[i]));
            Assert.That(rows[i].Get<Wrapped>().Value, Is.SameAs(values[i]));
            Assert.That(rows[i].Get<int>(), Is.EqualTo(100 + i));
            Assert.That(values[i].Inits, Is.EqualTo(1));
            Assert.That(values[i].Destroys, Is.Zero);
            Assert.That(scalarBuffer[i], Is.EqualTo(100 + i));
        }
        foreach (Entity row in rows) row.Delete();
        var liveClass = (Payload[])live.GetComponentStorage<Payload>().Buffer;
        var liveMixed = (Wrapped[])live.GetComponentStorage<Wrapped>().Buffer;
        for (int i = 0; i < rows.Length; i++)
        {
            Assert.That(values[i].Destroys, Is.EqualTo(1));
            Assert.That(liveClass.Any(p => ReferenceEquals(p, values[i])), Is.False);
            Assert.That(liveMixed.Any(p => ReferenceEquals(p.Value, values[i])), Is.False);
            Assert.That(classBuffer[i], Is.Null, $"class spill slot {i}");
            Assert.That(mixedBuffer[i].Value, Is.Null, $"wrapped spill slot {i}");
        }
        Assert.That(seed.Get<Payload>(), Is.SameAs(seedValue));
    }

    internal sealed class Payload : IInitable, IDestroyable
    {
        internal int Inits, Destroys;
        public void Init(Entity self) => Inits++;
        public void Destroy() => Destroys++;
    }

    internal readonly record struct Wrapped(Payload? Value);
    private sealed class CallbackAbort : Exception { }
}
