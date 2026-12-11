using Frent.Components;
using Frent.Core;
using Frent.Updating;
using static NUnit.Framework.Assert;

namespace Frent.Tests.Framework;

internal partial class TargetedMixedUpdateTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void MixedCallbacksRunOnceAcrossTagChanges(bool targeted)
    {
        using World world = new();
        var plain = world.Create(new Mixed(), 3);
        var eligible = world.Create(new Mixed(), 5);
        eligible.Tag<Eligible>();
        Run();
        That(Snapshot(plain), Is.EqualTo(1));
        That(Snapshot(eligible), Is.EqualTo(12));
        plain.Tag<Eligible>();
        eligible.Untag<Eligible>();
        Run();
        That(Snapshot(plain), Is.EqualTo(112));
        That(Snapshot(eligible), Is.EqualTo(121));

        void Run()
        {
            if (targeted)
                world.UpdateComponent(Component<Mixed>.ID);
            else
                world.Update();
        }
    }

    private static int Snapshot(Entity entity) => entity.Get<Mixed>().Calls;

    private struct Eligible;

    private partial struct Mixed : IUpdate, IUpdate<int>
    {
        public int Calls;
        public void Update() => Calls = Calls * 10 + 1;

        [IncludesTags(typeof(Eligible))]
        public void Update(ref int _) => Calls = Calls * 10 + 2;
    }
}
