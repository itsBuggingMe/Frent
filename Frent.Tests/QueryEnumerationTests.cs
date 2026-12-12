using Frent.Core;
using Frent.Systems;
using Frent.Tests.Helpers;
using static NUnit.Framework.Assert;

namespace Frent.Tests;

internal class QueryEnumerationTests
{
    [Test]
    public static void Enumerate_SingleComponent_WritesThroughRef()
    {
        using World world = new();
        Entity a = world.Create(new Struct1(1));
        Entity b = world.Create(new Struct1(2));

        foreach (ref var component in world.Query<Struct1>().Enumerate<Struct1>())
            component.Value += 10;

        That(a.Get<Struct1>().Value, Is.EqualTo(11));
        That(b.Get<Struct1>().Value, Is.EqualTo(12));
    }

    [Test]
    public static void TypedQuery_SingleComponent_WritesThroughRef()
    {
        using World world = new();
        Entity a = world.Create(new Struct1(1));

        foreach (ref var component in world.Query<Struct1>())
            component.Value = 7;

        That(a.Get<Struct1>().Value, Is.EqualTo(7));
    }

    [Test]
    public static void TypedQuery_TwoComponents_YieldsTuple()
    {
        using World world = new();
        world.Create(new Struct1(3), new Struct2(4));

        List<(int, int)> found = [];
        foreach (var (first, second) in world.Query<Struct1, Struct2>())
            found.Add((first.Value.Value, second.Value.Value));

        That(found, Is.EqualTo(new[] { (3, 4) }));
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public static void ExplicitDisable_TracksMatchingRows(bool builder, bool prime)
    {
        using World world = new();
        Query Build() => builder
            ? world.CreateQuery().Tagged<Disable>().With<Struct1>().Build()
            : world.CreateQuery([Rule.HasComponent(Component<Struct1>.ID), Rule.HasTag(Tag<Disable>.ID)]);

        Query? disabled = prime ? Build() : null;
        Entity a = world.Create(new Struct1(1));
        Entity b = world.Create(new Struct1(2));
        a.Tag(typeof(Struct2));
        b.Tag(typeof(Struct2));
        a.Tag(typeof(Disable));
        world.Create(new Struct2(3)).Tag(typeof(Disable));
        disabled ??= Build();
        Query enabled = world.Query<Struct1>();
        Query both = world.CreateQuery([Rule.IncludeDisabledRule, Rule.HasComponent(Component<Struct1>.ID)]);

        That(Rows(disabled), Is.EqualTo(new[] { a }));
        That(Rows(enabled), Is.EqualTo(new[] { b }));
        That(Rows(world.CreateQuery().Tagged<Struct2>().Build()), Is.EqualTo(new[] { b }));
        That(Rows(both), Is.EquivalentTo(new[] { a, b }));

        a.Untag(typeof(Disable));
        That(Rows(disabled), Is.Empty);
        b.Tag(typeof(Disable));
        That(Rows(disabled), Is.EqualTo(new[] { b }));
        That(Rows(enabled), Is.EqualTo(new[] { a }));

        static List<Entity> Rows(Query query)
        {
            List<Entity> rows = [];
            foreach (Entity entity in query.Entities)
                rows.Add(entity);
            return rows;
        }
    }
}
