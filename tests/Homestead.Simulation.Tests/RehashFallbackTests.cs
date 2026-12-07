using System.Reflection;
using System.Text;
using Homestead.Simulation.Ai;
using Homestead.Simulation.Map.Generation;
using Homestead.Simulation.Persistence;

namespace Homestead.Simulation.Tests;

public class RehashFallbackTests
{
    private const byte TagNull = 0, TagRef = 1, TagBoxed = 2, TagString = 3, TagType = 4;
    private const byte KindArray = 1, KindDelegate = 2;
    private const string EntriesField = "_entries", CountField = "_count";

    [Fact]
    public void A_collection_count_beyond_the_entries_fails_as_damaged()
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, dictionary);
        var patched = CorruptCount(stream.ToArray());
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(new MemoryStream(patched)));
        Assert.Equal(SaveProblem.Damaged, SaveLoadFailure.Of(e).Problem);
        Assert.Matches("^HS-2-[0-9A-F]{4}$", SaveLoadFailure.Of(e).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_string_keyed_dictionary_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        AssertRoundTripped(dictionary, RoundTrip(dictionary, forceRebuild));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_int_keyed_dictionary_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var dictionary = new Dictionary<int, string> { [1] = "one", [2] = "two", [3] = "three" };
        AssertRoundTripped(dictionary, RoundTrip(dictionary, forceRebuild));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_string_hash_set_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var set = new HashSet<string> { "a", "b", "c" };
        AssertRoundTripped(set, RoundTrip(set, forceRebuild));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dictionary_with_free_slots_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3, ["d"] = 4, ["e"] = 5 };
        dictionary.Remove("c"); // leaves a free slot between the entries
        AssertRoundTripped(dictionary, RoundTrip(dictionary, forceRebuild));
    }

    [Fact]
    public void A_world_loaded_through_the_rebuild_path_goes_on_like_the_saved_one()
    {
        var world = NewGame();
        for (int t = 0; t < 30 * World.TicksPerSecond; t++)
            world.Step();

        var loaded = RoundTrip(world, forceRebuild: true);
        Assert.Equal(Fingerprint(world), Fingerprint(loaded));
        for (int t = 0; t < 15 * World.TicksPerSecond; t++)
        {
            world.Step();
            loaded.Step();
            if (t % 600 == 0)
                Assert.Equal(Fingerprint(world), Fingerprint(loaded));
        }
        Assert.Equal(Fingerprint(world), Fingerprint(loaded));
    }

    private static T RoundTrip<T>(T graph, bool forceRebuild) where T : notnull
    {
        using var stream = new MemoryStream();
        Snapshot.Write(stream, graph);
        stream.Position = 0;
        Snapshot.ForceRebuild = forceRebuild;
        try { return Snapshot.Read<T>(stream); }
        finally { Snapshot.ForceRebuild = false; }
    }

    private static void AssertRoundTripped<TKey, TValue>(Dictionary<TKey, TValue> expected, Dictionary<TKey, TValue> loaded) where TKey : notnull
    {
        Assert.Equal(expected.Count, loaded.Count);
        Assert.Equal(expected.Keys, loaded.Keys);
        Assert.Equal(expected.Values, loaded.Values);
        foreach (var (key, value) in expected)
        {
            Assert.True(loaded.ContainsKey(key));
            Assert.True(loaded.TryGetValue(key, out var got));
            Assert.Equal(value, got);
        }
    }

    private static void AssertRoundTripped(HashSet<string> expected, HashSet<string> loaded)
    {
        Assert.Equal(expected.Count, loaded.Count);
        Assert.Equal(expected.ToArray(), loaded.ToArray()); // xunit compares sets unordered: arrays compare in order
        foreach (var item in expected)
            Assert.True(loaded.Contains(item));
    }

    /// Rewrites the root's _count to one past its entries array, walking the save exactly as the reader does.
    private static byte[] CorruptCount(byte[] saved)
    {
        using var stream = new MemoryStream(saved);
        using var input = new BinaryReader(stream);
        var names = new string[input.ReadInt32()]; // type table
        for (int t = 0; t < names.Length; t++)
        {
            names[t] = input.ReadString();
            if (!input.ReadBoolean())
                continue;
            int fields = input.ReadInt32();
            for (int f = 0; f < fields; f++)
            {
                input.ReadString();
                input.ReadInt32();
            }
        }
        int objects = input.ReadInt32(); // object table
        var typeIds = new int[objects];
        var lengths = new int[objects];
        for (int id = 0; id < objects; id++)
        {
            typeIds[id] = input.ReadInt32();
            byte kind = input.ReadByte();
            if (kind == KindArray)
                lengths[id] = input.ReadInt32();
            else if (kind == KindDelegate)
            {
                int calls = input.ReadInt32();
                for (int c = 0; c < calls; c++)
                {
                    input.ReadInt32();
                    input.ReadString();
                    int parameters = input.ReadInt32();
                    for (int p = 0; p < parameters; p++)
                        input.ReadInt32();
                    input.ReadBoolean();
                }
            }
        }
        if (input.ReadByte() != TagRef) // the root: a reference to the first object
            throw new InvalidDataException("The root is not a reference.");
        var rootType = Type.GetType(names[typeIds[input.ReadInt32()]])!;
        var patched = (byte[])saved.Clone();
        int entriesId = -1;
        foreach (var field in FieldsOf(rootType))
        {
            if (field.FieldType.IsValueType)
            {
                int size = WireSize(field.FieldType);
                if (size < 0)
                    throw new NotSupportedException($"{field.FieldType} is not fixed-width.");
                if (field.Name == CountField)
                {
                    BitConverter.GetBytes(lengths[entriesId] + 1).CopyTo(patched, (int)stream.Position);
                    return patched;
                }
                input.ReadBytes(size);
                continue;
            }
            byte tag = input.ReadByte(); // a reference field: tagged
            if (tag == TagNull)
                continue;
            if (tag == TagString)
            {
                input.ReadString();
                continue;
            }
            if (tag is not (TagRef or TagType))
                throw new InvalidDataException($"Unexpected tag {tag} for {field.Name}.");
            int referenced = input.ReadInt32();
            if (field.Name == EntriesField)
                entriesId = referenced;
        }
        throw new InvalidDataException($"{rootType} has no {CountField} field.");
    }

    private static IEnumerable<FieldInfo> FieldsOf(Type type)
    {
        var chain = new Stack<Type>();
        for (var t = type; t is not null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
            chain.Push(t);
        return chain.SelectMany(t => t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(f => !f.IsNotSerialized);
    }

    /// Fixed-width bytes on the wire, enums by their underlying type; -1 for anything the tagged path takes.
    private static int WireSize(Type type)
    {
        if (type.IsEnum)
            type = Enum.GetUnderlyingType(type);
        return Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean or TypeCode.Byte or TypeCode.SByte => 1,
            TypeCode.Char or TypeCode.Int16 or TypeCode.UInt16 => 2,
            TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Single => 4,
            TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Double => 8,
            TypeCode.Decimal => 16,
            _ => -1,
        };
    }

    private static World NewGame()
    {
        var map = RandomMapGenerator.Generate(RandomMapSettings.ParseName("random:2:mirror:7")!.Value.Settings, 7);
        var random = new Random(3);
        var (world, report) = OriginalScenario.Load(map, random: random, seed: 3);
        for (int player = 0; player < report.Catalogs.Count; player++)
            world.AiPlayers.Add(new AiPlayer(world, report.Catalogs[player], player, random: random));
        return world;
    }

    /// <summary>Everything that shows: tick, settlers, buildings, piles, map changes, mana.</summary>
    private static string Fingerprint(World world)
    {
        var text = new StringBuilder();
        text.Append(world.Tick).Append('\n');
        foreach (var s in world.Settlers.OrderBy(s => s.Id))
            text.Append($"{s.Id}:{s.Player}:{s.Profession}:{s.Trade}:{s.Position.X},{s.Position.Y}:{s.Carrying}:{s.Health}:{s.IsInside};");
        text.Append('\n');
        foreach (var b in world.Buildings.OrderBy(b => b.Id))
            text.Append($"{b.Id}:{b.Definition.Name}:{b.Player}:{b.State}:{b.Exists}:{string.Join(',', b.Piles.Select(p => p.Count))};");
        text.Append('\n');
        foreach (var p in world.Piles.OrderBy(p => p.Id))
            text.Append($"{p.Id}:{p.Material}:{p.Count}:{p.Position.X},{p.Position.Y};");
        text.Append('\n');
        var map = world.Map!;
        long sum = 0;
        for (int y = 0; y < map.Size; y++)
        for (int x = 0; x < map.Size; x++)
        {
            var point = new GridPoint(x, y);
            sum = sum * 31 + map.ObjectCodeAt(point) + map.HeightAt(point) * 7 + (map.OwnerAt(point) ?? -1) * 13;
        }
        text.Append(sum).Append('\n');
        for (int player = 0; player < 2; player++)
            text.Append(world.Magic.Mana(player)).Append(',');
        return text.ToString();
    }
}
