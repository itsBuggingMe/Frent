using NUnit.Framework;
using Frent.Core;
using Frent.Systems;
using Frent.Serialization;
using Frent.Tests.Helpers;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.Json;
using static NUnit.Framework.Assert;
using Frent.Components;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Frent.Tests;

internal class SerializationTests
{
    [Test]
    public void TestBasicSerialization()
    {
        using World world = new();
        var entity = world.Create<int>(42);
        
        string json = JsonWorldSerializer.Default.Serialize(world);
        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);
        
        var query = deserialized.CreateQuery().Build();
        Entity deserializedEntity = GetFirstEntity(query);
        That(deserializedEntity.Get<int>(), Is.EqualTo(42));
    }

    [Test]
    public void TestSerializationWithTags()
    {
        using World world = new();
        var entity = world.Create<int>(42);
        entity.Tag<Tag>();

        string json = JsonWorldSerializer.Default.Serialize(world);
        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);

        var query = deserialized.CreateQuery().Build();
        Entity deserializedEntity = GetFirstEntity(query);
        That(deserializedEntity.Tagged<Tag>(), Is.True);
        That(deserializedEntity.Get<int>(), Is.EqualTo(42));
    }

    [Test]
    public void TestSerializationWithTagsOnly()
    {
        using World world = new();
        var entity = world.Create();
        entity.Tag<Tag>();

        string json = JsonWorldSerializer.Default.Serialize(world);
        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);

        var query = deserialized.CreateQuery().Build();
        Entity deserializedEntity = GetFirstEntity(query);
        That(deserializedEntity.Tagged<Tag>(), Is.True);
    }


    [Test]
    public void TestCustomSerializerOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerOptions.Default)
        {
            WriteIndented = true,
        };

        var serializer = new JsonWorldSerializer(options);
        using World world = new();
        world.Create<int>(42);

        string json = serializer.Serialize(world);
        That(json, Does.Contain("\n"));
        That(json, Does.Contain("42"));
    }

    [Test]
    public void TestQueryFiltering()
    {
        using World world = new();
        world.Create(1);
        world.Create("test");
        
        var query = world.CreateQuery()
            .With<int>()
            .Build();

        string json = JsonWorldSerializer.Default.Serialize(world, query);
        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);

        var allQuery = deserialized.CreateQuery().Build();
        var intQuery = deserialized.Query<int>();
        var stringQuery = deserialized.Query<string>();

        That(CountEntities(allQuery), Is.EqualTo(1));
        That(CountEntities(intQuery), Is.EqualTo(1));
        That(CountEntities(stringQuery), Is.EqualTo(0));
    }

    [Test]
    public void TestStreamSerialization()
    {
        using World world = new();
        world.Create(42);

        using var stream = new MemoryStream();
        JsonWorldSerializer.Default.Serialize(stream, world);

        stream.Position = 0;
        using World deserialized = JsonWorldSerializer.Default.Deserialize(stream);

        var query = deserialized.CreateQuery().Build();
        Entity deserializedEntity = GetFirstEntity(query);
        That(deserializedEntity.Get<int>(), Is.EqualTo(42));
    }

    [TestCase("$types")]
    [TestCase("$impl")]
    [TestCase("Tags")]
    public void Deserialize_StreamSplitBeforeMetadataArray_RoundTrips(string property)
    {
        using World world = new();
        _ = Component<ChildClass>.ID;
        world.Create((BaseClass)new ChildClass()).Tag<Tag>();
        var serializer = JsonWorldSerializer.Default;
        string json = serializer.Serialize(world);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        byte[] key = Encoding.UTF8.GetBytes($"\"{property}\":");
        int offset = bytes.AsSpan().IndexOf(key);
        That(offset, Is.Positive);
        int split = offset + key.Length;
        That(bytes[split], Is.EqualTo((byte)'['));
        using var stream = new SplitStream(bytes, split);

        using World restored = serializer.Deserialize(stream);

        That(stream.FirstRead, Is.EqualTo(split));
        That(restored.EntityCount, Is.EqualTo(1));
        Entity entity = GetFirstEntity(restored.Query<BaseClass>());
        That(entity.Get<BaseClass>(), Is.TypeOf<ChildClass>());
        That(entity.Tagged<Tag>(), Is.True);
    }

    private sealed class SplitStream(byte[] bytes, int split) : MemoryStream(bytes)
    {
        public int FirstRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position != 0)
                return base.Read(buffer, offset, count);

            FirstRead = base.Read(buffer, offset, Math.Min(split, count));
            return FirstRead;
        }
    }

    [Test]
    public void TestMultipleComponents()
    {
        using World world = new();
        world.Create(42, "test");

        string json = JsonWorldSerializer.Default.Serialize(world);
        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);

        var query = deserialized.CreateQuery().Build();
        Entity deserializedEntity = GetFirstEntity(query);
        That(deserializedEntity.Get<int>(), Is.EqualTo(42));
        That(deserializedEntity.Get<string>(), Is.EqualTo("test"));
    }

    [Test]
    public void TestCustomConverter()
    {
        using World world = new();
        var archetype = EntityType.EntityTypeOf([Component<int>.ID], [Tag<Tag>.ID]);
        var compType = Component<int>.ID;

        world.Create(new CallbackTestComponent
        {
            ComponentType = compType,
            Archetype = archetype,
        });

        string json = JsonWorldSerializer.Default.Serialize(world);
        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);

        var query = deserialized.CreateQuery().Build();
        Entity deserializedEntity = GetFirstEntity(query);
        That(deserializedEntity.Get<CallbackTestComponent>().ComponentType, Is.EqualTo(compType));
        That(deserializedEntity.Get<CallbackTestComponent>().Archetype, Is.EqualTo(archetype));
    }

    [Test]
    public void Serialize_IgnoresNonSerializableComponent_MetadataStaysAligned()
    {
        JsonSerializerOptions options = new()
        {
            TypeInfoResolver = new BlockingResolver(typeof(NotSerializableComponent))
        };
        JsonWorldSerializer serializer = new(options, ignoreNonSerializableComponents: true);

        using World world = new();
        world.Create(42, new NotSerializableComponent(123));

        string json = serializer.Serialize(world);
        using World deserialized = serializer.Deserialize(json);

        Entity deserializedEntity = GetFirstEntity(deserialized.CreateQuery().Build());

        That(json, Does.Not.Contain(typeof(NotSerializableComponent).ToString()));
        That(deserializedEntity.Get<int>(), Is.EqualTo(42));
        That(deserializedEntity.TryHas<NotSerializableComponent>(), Is.False);
    }

    [Test]
    public void SerializeDeserialize_SparseComponent_RoundTrips()
    {
        using World world = new();
        world.Create(new SerializableSparseComponent { Value = 37 });

        string json = JsonWorldSerializer.Default.Serialize(world);
        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);

        Entity deserializedEntity = GetFirstEntity(deserialized.Query<SerializableSparseComponent>());

        That(deserializedEntity.Get<SerializableSparseComponent>().Value, Is.EqualTo(37));
    }

    [Test]
    public void Deserialize_InvokeInitersFalse_DoesNotInvokeIniters()
    {
        using World world = new();
        world.Create(
            new SerializableInitComponent { Value = 11 },
            new SerializableSparseInitComponent { Value = 22 });

        string json = JsonWorldSerializer.Default.Serialize(world);
        ResetSerializationIniterCounts();

        using World deserialized = JsonWorldSerializer.Default.Deserialize(json, invokeIniters: false);

        That(SerializableInitComponent.InitCount, Is.Zero);
        That(SerializableSparseInitComponent.InitCount, Is.Zero);
    }

    [Test]
    public void InheritedComponentType_KeepsType_RoundTrip()
    {
        using World world = new();
        world.Create((BaseClass)new ChildClass());

        string json = JsonWorldSerializer.Default.Serialize(world);

        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);

        Entity deserializedEntity = GetFirstEntity(deserialized.Query<BaseClass>());
        That(deserializedEntity.Get<BaseClass>() is ChildClass);
    }

    [JsonDerivedType(typeof(FirstVariant))]
    [JsonDerivedType(typeof(SecondVariant))]
    private abstract record ConfiguredBase;
    private sealed record FirstVariant(int Amount) : ConfiguredBase;
    private sealed record SecondVariant(string Label) : ConfiguredBase;

    [TestCase(false)]
    [TestCase(true)]
    public void ConfiguredDerivedType_RoundTripsWithoutSeparateComponentRegistration(bool second)
    {
        using World world = new();
        ConfiguredBase value = second ? new SecondVariant("saved") : new FirstVariant(37);
        world.Create(value);
        var serializer = new JsonWorldSerializer();

        using World restored = serializer.Deserialize(serializer.Serialize(world));

        That(restored.EntityCount, Is.EqualTo(1));
        That(GetFirstEntity(restored.Query<ConfiguredBase>()).Get<ConfiguredBase>(), Is.EqualTo(value));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ConfiguredDerivedType_RejectsAmbiguousNames(bool reverse)
    {
        const string name = "Frent.Tests.AmbiguousImplementation";
        Type first = BuildType(name, "Frent.AmbiguousImplementation.First");
        Type second = BuildType(name, "Frent.AmbiguousImplementation.Second");
        That(first, Is.Not.SameAs(second));
        That(first.ToString(), Is.EqualTo(second.ToString()));

        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type != typeof(ConfiguredAmbiguousBase))
                return;

            var options = new JsonPolymorphismOptions();
            options.DerivedTypes.Add(new JsonDerivedType(reverse ? second : first));
            options.DerivedTypes.Add(new JsonDerivedType(reverse ? first : second));
            info.PolymorphismOptions = options;
        });
        var serializer = new JsonWorldSerializer(new JsonSerializerOptions { TypeInfoResolver = resolver });

        using World world = new();
        world.Create((ConfiguredAmbiguousBase)Activator.CreateInstance(second)!);
        string json = serializer.Serialize(world);
        using var document = JsonDocument.Parse(json);
        That(document.RootElement[0].GetProperty("$impl")[0].GetString(), Is.EqualTo(name));

        Throws<InvalidOperationException>(() => { using World restored = serializer.Deserialize(json); });

        static Type BuildType(string name, string assemblyName)
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assemblyName), AssemblyBuilderAccess.RunAndCollect);
            return assembly.DefineDynamicModule(assemblyName)
                .DefineType(name, TypeAttributes.Public | TypeAttributes.Sealed, typeof(ConfiguredAmbiguousBase))
                .CreateType()!;
        }
    }

    private abstract record UnconfiguredBase;
    private sealed record Unregistered : UnconfiguredBase;
    private record DeclaredValue(int Count);
    private sealed record RegisteredVariant(int Count) : DeclaredValue(Count);

    [Test]
    public void Deserialize_AfterRefusedWorld_DiscardsUnusedImplementationNames()
    {
        _ = Component<RegisteredVariant>.ID;
        using World first = new();
        first.Create<UnconfiguredBase, DeclaredValue>(new Unregistered(), new RegisteredVariant(7));
        using World second = new();
        second.Create(new DeclaredValue(22));
        var serializer = new JsonWorldSerializer();
        string rejected = serializer.Serialize(first);
        string plain = serializer.Serialize(second);

        var error = Throws<InvalidOperationException>(() => { using World world = serializer.Deserialize(rejected); });
        That(error!.Message, Is.EqualTo($"{typeof(Unregistered)} not registered."));
        using World restored = serializer.Deserialize(plain);

        That(restored.EntityCount, Is.EqualTo(1));
        That(GetFirstEntity(restored.Query<DeclaredValue>()).Get<DeclaredValue>(), Is.EqualTo(new DeclaredValue(22)));
    }

    private sealed record NestedRead(int Count);

    private sealed class EmptyWorldConverter : JsonConverter<NestedRead>
    {
        internal JsonWorldSerializer Serializer = null!;
        internal string EmptyWorld = null!;
        internal int NestedReads;

        public override NestedRead Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using World nested = Serializer.Deserialize(EmptyWorld);
            That(nested.EntityCount, Is.Zero);
            NestedReads++;
            return new NestedRead(reader.GetInt32());
        }

        public override void Write(Utf8JsonWriter writer, NestedRead value, JsonSerializerOptions options)
            => writer.WriteNumberValue(value.Count);
    }

    [Test]
    public void Deserialize_ConverterReadsEmptyWorld_RetainsOuterImplementationNames()
    {
        _ = Component<RegisteredVariant>.ID;
        var options = new JsonSerializerOptions(JsonSerializerOptions.Default);
        var converter = new EmptyWorldConverter();
        options.Converters.Add(converter);
        var serializer = new JsonWorldSerializer(options);
        converter.Serializer = serializer;
        using World empty = new();
        converter.EmptyWorld = serializer.Serialize(empty);
        using World outer = new();
        outer.Create<NestedRead, DeclaredValue>(new NestedRead(6), new RegisteredVariant(22));

        using var stream = new MemoryStream();
        serializer.Serialize(stream, outer);
        stream.Position = 0;
        using World restored = serializer.Deserialize(stream);

        That(converter.NestedReads, Is.EqualTo(1));
        That(stream.CanRead, Is.True);
        That(restored.EntityCount, Is.EqualTo(1));
        Entity entity = GetFirstEntity(restored.Query<DeclaredValue>());
        That(entity.Get<NestedRead>(), Is.EqualTo(new NestedRead(6)));
        That(entity.Get<DeclaredValue>(), Is.EqualTo(new RegisteredVariant(22)));
    }

    [Test]
    public void Deserialize_InvokeInitersTrue_InvokesEachIniterOnce()
    {
        using World world = new();
        world.Create(
            new SerializableInitComponent { Value = 11 },
            new SerializableSparseInitComponent { Value = 22 });

        string json = JsonWorldSerializer.Default.Serialize(world);
        ResetSerializationIniterCounts();

        using World deserialized = JsonWorldSerializer.Default.Deserialize(json, invokeIniters: true);

        That(SerializableInitComponent.InitCount, Is.EqualTo(1));
        That(SerializableSparseInitComponent.InitCount, Is.EqualTo(1));
    }

    private static void ResetSerializationIniterCounts()
    {
        SerializableInitComponent.InitCount = 0;
        SerializableSparseInitComponent.InitCount = 0;
    }

    [Test]
    public void TestSerializationWithLinks()
    {
        using World world = new();
        Entity a = world.Create<int>(1);
        Entity b = world.Create<int>(2);
        Entity c = world.Create<int>(3);
        a.Link<LinkChild>(b);
        a.Link<LinkChild>(c);
        c.Link<LinkOwns>(a);

        string json = JsonWorldSerializer.Default.Serialize(world);
        using World deserialized = JsonWorldSerializer.Default.Deserialize(json);

        Entity da = default, db = default, dc = default;
        foreach (Entity e in deserialized.CreateQuery().Build().EnumerateWithEntities())
        {
            switch (e.Get<int>())
            {
                case 1: da = e; break;
                case 2: db = e; break;
                case 3: dc = e; break;
            }
        }

        That(da.IsNull, Is.False);
        That(db.IsNull, Is.False);
        That(dc.IsNull, Is.False);

        List<int> childTargets = [];
        foreach (Entity t in da.EnumerateOutgoingWithEntities<LinkChild>())
            childTargets.Add(t.Get<int>());
        childTargets.Sort();
        That(childTargets, Is.EqualTo(new[] { 2, 3 }));

        List<int> ownsTargets = [];
        foreach (Entity t in dc.EnumerateOutgoingWithEntities<LinkOwns>())
            ownsTargets.Add(t.Get<int>());
        That(ownsTargets, Is.EqualTo(new[] { 1 }));

        That(db.HasIncomingLink<LinkChild>(), Is.True);
        That(da.HasIncomingLink<LinkOwns>(), Is.True);
        That(da.HasOutgoingLink<LinkOwns>(), Is.False);
    }

    internal struct LinkChild : ILink;
    internal struct LinkOwns : ILink;

    private static Entity GetFirstEntity(Query query)
    {
        foreach (var entity in query.EnumerateWithEntities())
        {
            return entity;
        }
        throw new InvalidOperationException("No entities found in query");
    }

    private static int CountEntities(Query query)
    {
        int count = 0;
        foreach (var _ in query.EnumerateWithEntities())
        {
            count++;
        }
        return count;
    }

    internal struct Tag : ITag;

    internal struct CallbackTestComponent
    {
        public EntityType Archetype { get; set; }
        public ComponentID ComponentType { get; set; }
    }

    internal record struct NotSerializableComponent(int Value);

    internal struct SerializableSparseComponent : ISparseComponent
    {
        public int Value { get; set; }
    }

    internal struct SerializableInitComponent : IInitable
    {
        public static int InitCount;
        public int Value { get; set; }

        public void Init(Entity self)
        {
            InitCount++;
        }
    }

    internal struct SerializableSparseInitComponent : ISparseComponent, IInitable
    {
        public static int InitCount;
        public int Value { get; set; }

        public void Init(Entity self)
        {
            InitCount++;
        }
    }

    private sealed class BlockingResolver(Type blockedType) : IJsonTypeInfoResolver
    {
        private readonly DefaultJsonTypeInfoResolver _inner = new();

        public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options)
        {
            if (type == blockedType)
                return null;

            return _inner.GetTypeInfo(type, options);
        }
    }
}

public abstract class ConfiguredAmbiguousBase;
