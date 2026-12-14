using Frent.Components;
using Frent.Core;
using Frent.Tests.Helpers;
using NUnit.Framework.Constraints;
using static NUnit.Framework.Assert;

namespace Frent.Tests.Framework;
internal class Lifetime
{
    [Test]
    public void DestroyCalled_OnDelete()
    {
        using World world = new();
        int destroyCount = 0;

        List<Entity> entities = new List<Entity>();

        for (int i = 0; i < 10; i++)
        {

            var entity = world.Create<int, float, FilteredBehavior1>(default, default, new FilteredBehavior1(() => { }, null, () => destroyCount++));

            entities.Add(entity);
        }

        foreach (var entity in entities)
        {
            entity.Delete();
        }

        That(destroyCount, Is.EqualTo(10));
    }

    internal struct SparseDestroy(Action action) : ISparseComponent, IDestroyable
    {
        public void Destroy() => action();
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Delete_GrowingEntityTableRetiresHandle(bool buffered, bool sparse)
    {
        using World world = new();
        int calls = 0;
        void Spawn()
        {
            calls++;
            for (int i = 0; i < 300; i++)
                world.Create((long)i);
        }

        Entity removed = sparse
            ? world.Create(11, new SparseDestroy(Spawn))
            : world.Create(11, new LifetimeComponent(null, _ => Spawn()));
        Entity survivor = sparse ? world.Create(22) : world.Create(22, default(LifetimeComponent));
        if (buffered)
        {
            CommandBuffer commands = new(world);
            commands.DeleteEntity(removed);
            That(commands.Playback(), Is.True);
        }
        else
            removed.Delete();

        bool aliveAfterDelete = removed.IsAlive;
        Entity replacement = world.Create(33);
        That(calls, Is.EqualTo(1));
        That(aliveAfterDelete, Is.False);
        That(replacement.EntityID, Is.EqualTo(removed.EntityID));
        That(removed.IsAlive, Is.False);
        removed.Delete();
        That(replacement.Get<int>(), Is.EqualTo(33));
        That(survivor.Get<int>(), Is.EqualTo(22));
        That(world.EntityCount, Is.EqualTo(302));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Delete_GrowingTableThenMovingTargetPreservesRows(bool sparse)
    {
        using World world = new();
        Entity first = world.Create(11);
        Entity survivor = world.Create(22);
        void Move()
        {
            for (int i = 0; i < 300; i++)
                world.Create((long)i);
            first.Delete();
        }

        Entity removed = sparse ? world.Create(33, new SparseDestroy(Move)) : world.Create(33);
        if (!sparse)
            removed.OnDelete += _ => Move();

        removed.Delete();
        Entity a = world.Create(44);
        Entity b = world.Create(55);
        That(survivor.Get<int>(), Is.EqualTo(22));
        That(first.IsAlive, Is.False);
        That(removed.IsAlive, Is.False);
        That(a.Get<int>(), Is.EqualTo(44));
        That(b.Get<int>(), Is.EqualTo(55));
    }

    [Test]
    public void InitCalled_WhenCreated()
    {
        using World world = new();

        for (int i = 0; i < 10; i++)
        {
            Entity e1 = default;

            var entity = world.Create<int, float, FilteredBehavior1>(default, default, new FilteredBehavior1(() => { }, e => e1 = e));

            That(e1, Is.EqualTo(entity));
        }
    }

    [Test]
    public void LifetimeCalled_AddRemove()
    {
        using World world = new();

        TestForLifetimeInvocation(world, (w, c) =>
        {
            Entity e = w.Create();
            e.Add(c);
            e.Remove<LifetimeComponent>();
        });
    }

    [Test]
    public void LifetimeCalled_CreateDelete()
    {
        using World world = new();

        TestForLifetimeInvocation(world, (w, c) =>
        {
            Entity e = w.Create(c);
            e.Delete();
        });
    }

    [Test]
    public void DestroyCalled_OnWorldDispose()
    {
        World world = new();

        TestForLifetimeInvocation(world, (w, c) =>
        {
            Entity e = w.Create(c);
            w.Dispose();
        });
    }

    private void TestForLifetimeInvocation(World world, Action<World, LifetimeComponent> action)
    {
        bool initFlag = false;
        bool destroyFlag = false;
        
        action(world, new LifetimeComponent(e => initFlag = true, e => destroyFlag = true));

        That(initFlag, Is.True);
        That(destroyFlag, Is.True);
    }

    internal struct LifetimeComponent(Action<Entity>? init, Action<Entity>? destroy) : IInitable, IDestroyable
    {
        private Entity _self;
        public void Init(Entity self) => init?.Invoke(_self = self);
        public void Destroy() => destroy?.Invoke(_self);
    }
}
