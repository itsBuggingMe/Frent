using Frent.Components;
using static NUnit.Framework.Assert;

namespace Frent.Tests;

internal class DeferredQueryUpdateTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Update_DoesNotRepeatAnEntityCreatedDuringAnEarlierQuery(bool enableAfterQuery)
    {
        using World world = new(updateDeferredCreationEntities: !enableAfterQuery);
        world.Create(7);
        Entity earlier = default;
        var spawn = new Spawn(world);

        foreach (ref var value in world.Query<int>())
            earlier = world.Create(new CountUpdate(spawn));

        world.UpdateDeferredCreationEntities = true;
        world.Update();

        That(earlier.Get<CountUpdate>().Calls, Is.EqualTo(1));
        That(spawn.Child.Get<ChildUpdate>().Calls, Is.EqualTo(1));
    }

    internal sealed class Spawn(World world)
    {
        internal readonly World World = world;
        internal Entity Child;
    }

    internal struct CountUpdate(Spawn spawn) : ISparseComponent, IUpdate
    {
        internal int Calls;

        public void Update()
        {
            if (++Calls == 1)
                spawn.Child = spawn.World.Create(new ChildUpdate());
        }
    }

    internal struct ChildUpdate : IUpdate
    {
        internal int Calls;

        public void Update() => Calls++;
    }
}
