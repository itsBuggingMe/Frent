using Frent.Core;
using Frent.Serialization;
using System.Text.Json;
using static NUnit.Framework.Assert;

namespace Frent.Tests;

internal sealed class MixedImplementationMetadataTests
{
    private record struct LeadingValue(int Value);
    private record struct TrailingValue(int Value);

    private class Declared
    {
        public int Kind { get; set; }
    }

    private sealed class Derived : Declared
    {
        public string Label { get; set; } = "";
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MixedComponents_RetainDeclaredAndImplementationTypes(bool derivedFirst)
    {
        _ = Component<Derived>.ID;
        using World world = new();
        world.Create(53);
        Declared value = new Derived { Kind = 17, Label = "saved" };
        if (derivedFirst)
            world.Create(value, new TrailingValue(37));
        else
            world.Create(new LeadingValue(37), value);
        world.Create(67L);

        var serializer = new JsonWorldSerializer();
        string json = serializer.Serialize(world);
        using var document = JsonDocument.Parse(json);
        int metadataCount = 0;
        foreach (var row in document.RootElement.EnumerateArray())
        {
            if (!row.TryGetProperty("$impl", out var implementation))
                continue;

            metadataCount++;
            That(implementation.GetArrayLength(), Is.EqualTo(2));
            That(implementation[derivedFirst ? 0 : 1].GetString(), Is.EqualTo(typeof(Derived).ToString()));
            That(implementation[derivedFirst ? 1 : 0].ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
        That(metadataCount, Is.EqualTo(1));

        using World restored = serializer.Deserialize(json);
        That(restored.EntityCount, Is.EqualTo(3));
        That(FindOnly(restored.Query<int>()).Get<int>(), Is.EqualTo(53));
        That(FindOnly(restored.Query<long>()).Get<long>(), Is.EqualTo(67L));
        Entity entity = FindOnly(restored.Query<Declared>());
        That(entity.Get<Declared>(), Is.TypeOf<Derived>());
        var derived = (Derived)entity.Get<Declared>();
        That(derived.Kind, Is.EqualTo(17));
        That(derived.Label, Is.EqualTo("saved"));
        That(derivedFirst ? entity.Get<TrailingValue>().Value : entity.Get<LeadingValue>().Value, Is.EqualTo(37));
    }

    private static Entity FindOnly(Frent.Systems.Query query)
    {
        var enumerator = query.EnumerateWithEntities().GetEnumerator();
        try
        {
            That(enumerator.MoveNext(), Is.True);
            Entity entity = enumerator.Current;
            That(enumerator.MoveNext(), Is.False);
            return entity;
        }
        finally
        {
            enumerator.Dispose();
        }
    }
}
