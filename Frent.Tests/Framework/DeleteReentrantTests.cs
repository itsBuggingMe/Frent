using Frent.Core;
using static NUnit.Framework.Assert;

namespace Frent.Tests.Framework;

internal class DeleteReentrantTests
{
    [TestCase(0, false, false)]
    [TestCase(0, false, true)]
    [TestCase(0, true, false)]
    [TestCase(0, true, true)]
    [TestCase(1, false, false)]
    [TestCase(1, false, true)]
    [TestCase(1, true, false)]
    [TestCase(1, true, true)]
    [TestCase(2, false, false)]
    [TestCase(2, false, true)]
    [TestCase(2, true, false)]
    [TestCase(2, true, true)]
    public void DeleteCallbackDoesNotRetireReplacement(int route, bool worldHook, bool replace)
    {
        using World world = new();
        Entity bystander = world.Create(11), target = world.Create(22), last = world.Create(33);
        Entity replacement = default;
        bool entered = false;
        int hookCalls = 0, observerCalls = 0;
        void Reenter(Entity current)
        {
            if (current != target)
                return;
            hookCalls++;
            if (entered)
                return;
            entered = true;
            current.Delete();
            That(current.IsAlive, Is.False);
            if (!replace)
                return;
            replacement = world.Create(44L);
            That(replacement.EntityID, Is.EqualTo(target.EntityID));
            That(replacement.Get<long>(), Is.EqualTo(44L));
        }

        if (worldHook)
            world.EntityDeleted += Reenter;
        else
            target.OnDelete += Reenter;
        target.OnDelete += current =>
        {
            That(current.IsAlive, Is.True);
            That(current.Get<int>(), Is.EqualTo(22));
            observerCalls++;
        };

        switch (route)
        {
            case 0:
                target.Delete();
                break;
            case 1:
                CommandBuffer commands = new(world);
                commands.DeleteEntity(target);
                That(commands.Playback(), Is.True);
                break;
            default:
                foreach (var entity in world.Query<int>().EnumerateWithEntities())
                {
                    if (entity != target)
                        continue;
                    target.Delete();
                    That(target.IsAlive, Is.True);
                    That(hookCalls, Is.Zero);
                    break;
                }
                break;
        }

        That(hookCalls, Is.EqualTo(2));
        That(observerCalls, Is.EqualTo(1));
        That(target.IsAlive, Is.False);
        That(bystander.Get<int>(), Is.EqualTo(11));
        That(last.Get<int>(), Is.EqualTo(33));
        That(world.EntityCount, Is.EqualTo(replace ? 3 : 2));
        if (!replace)
            return;
        That(replacement.IsAlive, Is.True);
        That(replacement.Get<long>(), Is.EqualTo(44L));
        target.Delete();
        That(replacement.IsAlive, Is.True);
    }
}
