using Frent.Core;
using Frent.Tests.Helpers;
using static NUnit.Framework.Assert;

namespace Frent.Tests;

internal class CommandBufferTests
{
    [Test]
    public void Create_CreatesEntityOnPlayback()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        Entity e = commandBuffer.Entity()
            .With<Struct1>(default)
            .With<Struct2>(default)
            .With<Struct3>(default)
            .End();

        That(e.ComponentTypes, Is.Empty);

        commandBuffer.Playback();

        That(e.ComponentTypes, Does.Contain(Component<Struct1>.ID));
        That(e.ComponentTypes, Does.Contain(Component<Struct2>.ID));
        That(e.ComponentTypes, Does.Contain(Component<Struct3>.ID));
    }

    [Test]
    public void Create_PlaybackKeepsSwappedPlaceholderEntityLocationValid()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        Entity buffered = commandBuffer.Entity()
            .With(42)
            .End();
        Entity survivor = world.Create();

        commandBuffer.Playback();
        survivor.Add("alive");

        That(buffered.Get<int>(), Is.EqualTo(42));
        That(survivor.Get<string>(), Is.EqualTo("alive"));
        That(survivor.IsAlive, Is.True);
    }

    private sealed class RecordedPayload;

    [TestCase(false)]
    [TestCase(true)]
    public void Create_PlaybackSkipsDeletedPlaceholderAndReleasesHandles(bool reuse)
    {
        using var world = new World();
        var buffer = new CommandBuffer(world);
        var survivor = buffer.Entity().With(17).End();
        var removed = buffer.Entity().With(new RecordedPayload()).With(31).End();
        int index = buffer._createEntityComponents[1].Index;
        removed.Delete();
        Entity replacement = default;
        if (reuse)
        {
            replacement = world.Create("untouched");
            That(replacement.EntityID, Is.EqualTo(removed.EntityID));
            That(replacement.EntityVersion, Is.Not.EqualTo(removed.EntityVersion));
        }

        List<Entity> created = [];
        world.EntityCreated += created.Add;
        That(buffer.Playback(), Is.True);
        That(removed.IsAlive, Is.False);
        That(survivor.Get<int>(), Is.EqualTo(17));
        if (reuse)
        {
            That(replacement.Has<RecordedPayload>(), Is.False);
            That(replacement.Has<int>(), Is.False);
            That(replacement.Get<string>(), Is.EqualTo("untouched"));
        }
        That(created, Is.EqualTo(new[] { survivor }));
        That(Component<RecordedPayload>.GeneralComponentStorage.Buffer[index], Is.Null);
        That(buffer.Playback(), Is.False);
    }

    private sealed class AbortedPayload;
    private sealed class DiscardedPayload;

    [Test]
    public void Clear_AfterCreateCallbackThrowsPreservesNewHandles()
    {
        using var world = new World();
        var buffer = new CommandBuffer(world);
        var pending = buffer.Entity().With(1).End();
        var active = buffer.Entity().With(new AbortedPayload()).End();
        var discarded = buffer.Entity().With(new DiscardedPayload()).End();
        discarded.Delete();
        world.EntityCreated += e =>
        {
            if (e == active)
                throw new InvalidOperationException();
        };

        Throws<InvalidOperationException>(() => buffer.Playback());
        var a = new AbortedPayload();
        var b = new DiscardedPayload();
        using var first = ComponentHandle.Create(a);
        using var second = ComponentHandle.Create(b);
        buffer.Clear();
        That(pending.IsAlive, Is.False);
        That(first.Retrieve<AbortedPayload>(), Is.SameAs(a));
        That(second.Retrieve<DiscardedPayload>(), Is.SameAs(b));
    }

    private sealed class CallbackPayload;

    [Test]
    public void Create_CallbackClearsAndReusesBuffer()
    {
        using var world = new World();
        var buffer = new CommandBuffer(world);
        var active = buffer.Entity().With(7).End();
        var payload = new CallbackPayload();
        Entity next = default;
        world.EntityCreated += e =>
        {
            if (e != active)
                return;
            buffer.Clear();
            next = buffer.Entity().With(payload).End();
        };

        That(buffer.Playback(), Is.True);
        That(active.Get<int>(), Is.EqualTo(7));
        That(next.Get<CallbackPayload>(), Is.SameAs(payload));
        That(buffer.Playback(), Is.False);
    }

    [Test]
    public void HasBufferItem_ReturnsTrueIfBufferItemExists()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        That(commandBuffer.HasBufferItems, Is.False);

        commandBuffer.Entity()
            .With<Struct1>(default)
            .With<Struct2>(default)
            .With<Struct3>(default)
            .End();

        That(commandBuffer.HasBufferItems, Is.True);
    }

    [Test]
    public void Clear_ClearsBufferItems()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        var e = commandBuffer.Entity()
            .With<Struct1>(default)
            .With<Struct2>(default)
            .With<Struct3>(default)
            .End();

        commandBuffer.AddComponent(e, new Class1());

        commandBuffer.Clear();

        That(commandBuffer.HasBufferItems, Is.False);
        That(world.EntityCount, Is.Zero);
    }

    [Test]
    public void Clear_ClearsAllBufferItemTypes()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        var e = world.Create();
        commandBuffer.AddComponent(e, new Class1());
        commandBuffer.Tag<Struct1>(e);
        commandBuffer.Untag<Struct1>(e);

        commandBuffer.Clear();

        That(commandBuffer.HasBufferItems, Is.False);
        That(commandBuffer.Playback(), Is.False);
        That(e.Has<Class1>(), Is.False);
        That(e.Tagged<Struct1>(), Is.False);
    }

    [Test]
    public void End_WithoutEntity_Throws()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        Throws<InvalidOperationException>(() => commandBuffer.End());
        That(world.EntityCount, Is.Zero);
    }

    [Test]
    public void AddComponentGeneric_AddsComponentOnPlayback()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        var e1 = commandBuffer.Entity()
            .End();

        var e2 = world.Create();

        commandBuffer.AddComponent(e1, new Class1());
        commandBuffer.AddComponent(e2, new Class2());

        commandBuffer.Playback();

        That(e1.ComponentTypes, Does.Contain(Component<Class1>.ID));
        That(e2.ComponentTypes, Does.Contain(Component<Class2>.ID));

        That(e1.Get<Class1>(), Is.Not.Null);
        That(e2.Get<Class2>(), Is.Not.Null);
    }

    [Test]
    public void AddComponentAs_AddsComponentOnPlayback()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        var e1 = commandBuffer.Entity()
            .End();

        Component.RegisterComponent<ChildClass>();

        commandBuffer.AddComponent(e1, Component<BaseClass>.ID, new ChildClass());

        commandBuffer.Playback();

        That(e1.ComponentTypes, Does.Contain(Component<BaseClass>.ID));
        That(e1.ComponentTypes, Does.Not.Contain(Component<ChildClass>.ID));

        That(e1.Get<BaseClass>(), Is.Not.Null);
    }

    [Test]
    public void DeleteEntity_DeletesEntity()
    {
        using World world = new World();
        List<Entity> entities = new();
        for(int i = 0; i < 100; i++)
            entities.Add(world.Create(new Struct1(), new Struct2(), new Class1()));

        CommandBuffer commandBuffer = new CommandBuffer(world);

        foreach (var item in entities)
        {
            commandBuffer.DeleteEntity(item);
        }

        commandBuffer.Playback();
    }

    [Test]
    public void RemoveComponentGeneric_RemoveComponentOnPlayback()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        var e1 = commandBuffer.Entity()
            .With<Class1>(new())
            .End();

        var e2 = world.Create(new Class2());

        commandBuffer.RemoveComponent<Class1>(e1);
        commandBuffer.RemoveComponent<Class2>(e2);

        commandBuffer.Playback();

        That(e1.ComponentTypes, Does.Not.Contain(Component<Class1>.ID));
        That(e2.ComponentTypes, Does.Not.Contain(Component<Class2>.ID));
    }

    [Test]
    public void RemoveComponentAs_RemoveComponentOnPlayback()
    {
        using World world = new World();
        CommandBuffer commandBuffer = new CommandBuffer(world);

        var e1 = commandBuffer.Entity()
            .With<BaseClass>(new ChildClass())
            .End();

        commandBuffer.RemoveComponent(e1, Component<BaseClass>.ID);

        commandBuffer.Playback();

        That(e1.ComponentTypes, Does.Not.Contain(Component<BaseClass>.ID));
    }
}
