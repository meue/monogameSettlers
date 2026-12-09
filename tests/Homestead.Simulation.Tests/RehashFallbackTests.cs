using System.Reflection;
using System.Text;
using Homestead.Simulation.Ai;
using Homestead.Simulation.Map.Generation;
using Homestead.Simulation.Persistence;

namespace Homestead.Simulation.Tests;

public class RehashFallbackTests
{
    private const byte TagNull = 0, TagRef = 1, TagString = 3, TagType = 4;
    private const byte KindArray = 1, KindDelegate = 2;
    private const string EntriesField = "_entries", CountField = "_count", FreeCountField = "_freeCount", BucketsField = "_buckets", HashCodeField = "hashCode";

    [Fact]
    public void A_collection_count_beyond_the_entries_fails_as_damaged()
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, dictionary);
        var patched = CorruptSave(stream.ToArray(), Corruption.CountBeyondEntries);
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(new MemoryStream(patched)));
        Assert.Equal(SaveProblem.Damaged, SaveLoadFailure.Of(e).Problem);
        Assert.Matches("^HS-2-[0-9A-F]{4}$", SaveLoadFailure.Of(e).Code);
    }

    [Fact]
    public void A_rebuilt_collection_holding_fewer_entries_than_claimed_fails_as_damaged()
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, dictionary);
        AssertRebuiltLoadFailsAsDamaged(CorruptSave(stream.ToArray(), Corruption.FreeCountMinusOne));
    }

    [Fact]
    public void A_reset_rebuilt_collection_holding_fewer_entries_than_claimed_fails_as_damaged()
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, dictionary);
        var spliced = RenameBucketsTo(stream.ToArray(), "System.Single[]");
        var patched = CorruptSave(spliced, Corruption.FreeCountMinusOne);
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(new MemoryStream(patched)));
        Assert.Equal(SaveProblem.Damaged, SaveLoadFailure.Of(e).Problem);
        Assert.Matches("^HS-2-[0-9A-F]{4}$", SaveLoadFailure.Of(e).Code);
    }

    [Fact]
    public void A_rebuilt_collection_keeping_fewer_entries_than_held_fails_as_damaged()
    {
        var set = new HashSet<string> { "a", "b" };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, set);
        AssertRebuiltLoadFailsAsDamaged(CorruptSave(stream.ToArray(), Corruption.SecondEntryValue));
    }

    [Fact]
    public void A_reset_rebuilt_collection_keeping_fewer_entries_than_held_fails_as_damaged()
    {
        var set = new HashSet<string> { "a", "b" };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, set);
        var spliced = RenameBucketsTo(stream.ToArray(), "System.Single[]");
        var patched = CorruptSave(spliced, Corruption.SecondEntryValue);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_empty_dictionary_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var dictionary = new Dictionary<string, int>();
        var loaded = RoundTrip(dictionary, forceRebuild);
        Assert.Empty(loaded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_empty_hash_set_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var set = new HashSet<string>();
        var loaded = RoundTrip(set, forceRebuild);
        Assert.Empty(loaded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_empty_dictionary_with_allocated_capacity_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var dictionary = new Dictionary<string, int>(8);
        var loaded = RoundTrip(dictionary, forceRebuild);
        Assert.Empty(loaded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_empty_hash_set_with_allocated_capacity_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var set = new HashSet<string>(8);
        var loaded = RoundTrip(set, forceRebuild);
        Assert.Empty(loaded);
    }

    [Fact]
    public void A_saved_buckets_type_renamed_to_uint32_round_trips()
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, dictionary);
        var spliced = RenameBucketsTo(stream.ToArray(), "System.UInt32[]");
        var loaded = Snapshot.Read<Dictionary<string, int>>(new MemoryStream(spliced));
        AssertRoundTripped(dictionary, loaded);
    }

    [Fact]
    public void A_saved_buckets_type_renamed_to_single_is_rescued_without_the_test_hook()
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, dictionary);
        var spliced = RenameBucketsTo(stream.ToArray(), "System.Single[]");
        var loaded = Snapshot.Read<Dictionary<string, int>>(new MemoryStream(spliced));
        AssertRoundTripped(dictionary, loaded);
    }

    [Fact]
    public void A_saved_buckets_type_renamed_to_single_is_rescued_for_hash_sets_without_the_test_hook()
    {
        var set = new HashSet<string> { "a", "b", "c" };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, set);
        var spliced = RenameBucketsTo(stream.ToArray(), "System.Single[]");
        var loaded = Snapshot.Read<HashSet<string>>(new MemoryStream(spliced));
        AssertRoundTripped(set, loaded);
    }

    [Fact]
    public void A_dictionary_subclass_with_a_tampered_entry_hash_is_restored()
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, dictionary);
        var spliced = RenameRootTypeTo(stream.ToArray(), typeof(RenamedDictionary));
        var patched = CorruptSave(spliced, Corruption.FirstEntryHashCode);
        var loaded = Snapshot.Read<RenamedDictionary>(new MemoryStream(patched));
        AssertRoundTripped(dictionary, loaded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dictionary_subclass_round_trips_through_both_load_paths(bool forceRebuild)
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, dictionary);
        var spliced = RenameRootTypeTo(stream.ToArray(), typeof(RenamedDictionary));
        Snapshot.ForceRebuild = forceRebuild;
        try { var loaded = Snapshot.Read<RenamedDictionary>(new MemoryStream(spliced)); AssertRoundTripped(dictionary, loaded); }
        finally { Snapshot.ForceRebuild = false; }
    }

    [Fact]
    public void A_hash_set_subclass_round_trips()
    {
        var set = new HashSet<string> { "a", "b", "c" };
        using var stream = new MemoryStream();
        Snapshot.Write(stream, set);
        var spliced = RenameRootTypeTo(stream.ToArray(), typeof(RenamedSet));
        var loaded = Snapshot.Read<RenamedSet>(new MemoryStream(spliced));
        AssertRoundTripped(set, loaded);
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
            Assert.Contains(item, loaded);
    }

    /// Loads the corrupted save through the rebuild path and asserts it fails as damaged data.
    private static void AssertRebuiltLoadFailsAsDamaged(byte[] patched)
    {
        Snapshot.ForceRebuild = true;
        try
        {
            var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(new MemoryStream(patched)));
            Assert.Equal(SaveProblem.Damaged, SaveLoadFailure.Of(e).Problem);
            Assert.Matches("^HS-2-[0-9A-F]{4}$", SaveLoadFailure.Of(e).Code);
        }
        finally { Snapshot.ForceRebuild = false; }
    }

    /// What <see cref="CorruptSave"/> rewrites: the root's _count to one past its entries array, its
    /// _freeCount to minus one, the second entry's value "b" to "a", or the first entry's hashCode to XOR 1.
    private enum Corruption { CountBeyondEntries, FreeCountMinusOne, SecondEntryValue, FirstEntryHashCode }

    /// Rewrites the save as <paramref name="how"/> picks, walking it exactly as the reader does.
    private static byte[] CorruptSave(byte[] saved, Corruption how)
    {
        using var stream = new MemoryStream(saved);
        using var input = new BinaryReader(stream);
        var header = ReadHeader(input);
        var patched = (byte[])saved.Clone();
        int bucketsId = -1, entriesId = -1;
        foreach (var field in FieldsOf(header.RootType))
        {
            if (field.FieldType.IsValueType)
            {
                if (field.Name == CountField && how == Corruption.CountBeyondEntries)
                {
                    BitConverter.GetBytes(header.Lengths[entriesId] + 1).CopyTo(patched, (int)stream.Position);
                    return patched;
                }
                if (field.Name == FreeCountField && how == Corruption.FreeCountMinusOne)
                {
                    BitConverter.GetBytes(-1).CopyTo(patched, (int)stream.Position);
                    return patched;
                }
                SkipFixed(field.FieldType, input);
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
            if (field.Name == BucketsField)
                bucketsId = referenced;
            else if (field.Name == EntriesField)
                entriesId = referenced;
        }
        if (how == Corruption.CountBeyondEntries)
            throw new InvalidDataException($"{header.RootType} has no {CountField} field.");
        if (how == Corruption.FreeCountMinusOne)
            throw new InvalidDataException($"{header.RootType} has no {FreeCountField} field.");
        if (entriesId < 1)
            throw new InvalidDataException($"{header.RootType} has no {EntriesField} array.");
        for (int id = 1; id < entriesId; id++)
        {
            if (id != bucketsId)
                throw new InvalidDataException($"{header.Names[header.TypeIds[id]]} sits between the root and its entries.");
            var element = header.Element(bucketsId);
            for (int i = 0; i < header.Lengths[bucketsId]; i++)
                SkipFixed(element, input);
        }
        if (how == Corruption.FirstEntryHashCode)
            PatchFirstEntryHashCode(patched, input, header.Element(entriesId), header.Lengths[entriesId]);
        else
            PatchSecondEntryValue(patched, input, header.Element(entriesId), header.Lengths[entriesId]);
        return patched;
    }

    /// Renames the root's saved _buckets type System.Int32[] to <paramref name="newName"/>, which must keep the
    /// 4-byte element: System.UInt32[] is reduced-type compatible, so the int[] field keeps it; System.Single[]
    /// is not, so the field drops it — the rebuild rescue; System.UInt64[] would double the raw read width.
    private static byte[] RenameBucketsTo(byte[] saved, string newName)
    {
        using var stream = new MemoryStream(saved);
        using var input = new BinaryReader(stream);
        var header = ReadHeader(input);
        var buckets = FieldsOf(header.RootType).Single(f => f.Name == BucketsField);
        string name = buckets.DeclaringType!.Name + "." + buckets.Name;
        int rootType = header.TypeIds[0]; // the root object is id 0
        int target = header.Fields[rootType].Single(f => f.Name == name).TypeId;
        string oldName = header.Names[target];
        Assert.Equal(typeof(int[]), Type.GetType(oldName));

        int at = header.NameOffsets[target]; // the name's 7-bit length prefix
        int oldLength = Encoding.UTF8.GetByteCount(oldName);
        Assert.Equal(oldLength, saved[at]); // a 1-byte prefix: the name fits in 127 bytes
        byte[] nameBytes = Encoding.UTF8.GetBytes(newName);
        Assert.True(nameBytes.Length < 128);
        using var patched = new MemoryStream();
        patched.Write(saved, 0, at);
        patched.WriteByte((byte)nameBytes.Length);
        patched.Write(nameBytes);
        patched.Write(saved, at + 1 + oldLength, saved.Length - at - 1 - oldLength);
        return patched.ToArray();
    }

    /// <summary>Splices the root's own type-table entry name to <paramref name="newType"/>: the writer's assembly
    /// gate refuses test-assembly types, so a hash-collection subclass is faked by renaming the saved root. The
    /// saved AssemblyQualifiedName exceeds 127 bytes (a multi-byte 7-bit prefix, decoded here); the short
    /// "FullName, AssemblyName" form fits one byte and resolves in-process.</summary>
    private static byte[] RenameRootTypeTo(byte[] saved, Type newType)
    {
        using var stream = new MemoryStream(saved);
        using var input = new BinaryReader(stream);
        var header = ReadHeader(input);
        int entry = header.TypeIds[0]; // the root object is id 0
        int at = header.NameOffsets[entry]; // the name's 7-bit length prefix
        string oldName = header.Names[entry];
        int prefix = 0, oldBytes = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte b = saved[at + prefix++];
            oldBytes |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                break;
        }
        Assert.Equal(Encoding.UTF8.GetByteCount(oldName), oldBytes);
        string name = newType.FullName + ", " + newType.Assembly.GetName().Name;
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        Assert.True(nameBytes.Length < 128);
        using var patched = new MemoryStream();
        patched.Write(saved, 0, at);
        patched.WriteByte((byte)nameBytes.Length);
        patched.Write(nameBytes);
        patched.Write(saved, at + prefix + oldBytes, saved.Length - at - prefix - oldBytes);
        return patched.ToArray();
    }

    /// The header of a save: the type names (each with its byte offset and saved field list), each object's
    /// type id and array length, and the root type.
    private sealed record SaveHeader(string[] Names, int[] NameOffsets, (string Name, int TypeId)[][] Fields, int[] TypeIds, int[] Lengths, Type RootType)
    {
        public Type Element(int id) => Type.GetType(Names[TypeIds[id]])!.GetElementType()!;
    }

    /// Reads the type table, the object table and the root reference; the stream is left at the root's contents.
    private static SaveHeader ReadHeader(BinaryReader input)
    {
        var names = new string[input.ReadInt32()]; // type table
        var offsets = new int[names.Length];
        var fields = new (string, int)[names.Length][];
        for (int t = 0; t < names.Length; t++)
        {
            offsets[t] = (int)input.BaseStream.Position; // the entry name's 7-bit length prefix
            names[t] = input.ReadString();
            if (!input.ReadBoolean())
                continue;
            var entryFields = new (string, int)[input.ReadInt32()];
            for (int f = 0; f < entryFields.Length; f++)
                entryFields[f] = (input.ReadString(), input.ReadInt32());
            fields[t] = entryFields;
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
        return new SaveHeader(names, offsets, fields, typeIds, lengths, Type.GetType(names[typeIds[input.ReadInt32()]])!);
    }

    /// Rewrites the second entry's inline string value "b" to "a", walking the entries as the reader does.
    private static void PatchSecondEntryValue(byte[] patched, BinaryReader input, Type entryType, int length)
    {
        var fields = FieldsOf(entryType).ToArray();
        for (int element = 0; element < length; element++)
            foreach (var field in fields)
            {
                if (field.FieldType.IsValueType)
                {
                    SkipFixed(field.FieldType, input);
                    continue;
                }
                byte tag = input.ReadByte();
                if (tag == TagNull)
                    continue;
                if (tag == TagString)
                {
                    int before = (int)input.BaseStream.Position;
                    string text = input.ReadString();
                    if (element == 1 && field.FieldType == typeof(string))
                    {
                        if (text != "b")
                            throw new InvalidDataException($"The second entry's value reads {text}, not b.");
                        patched[before + 1] = (byte)'a'; // a 1-char string: one prefix byte, then the text
                    }
                    continue;
                }
                if (tag is not (TagRef or TagType))
                    throw new InvalidDataException($"Unexpected tag {tag} for {field.Name}.");
                input.ReadInt32();
            }
    }

    /// Patches the first entry's leading hashCode by XOR 1: a wrong-but-plausible hash, as another process would leave behind.
    private static void PatchFirstEntryHashCode(byte[] patched, BinaryReader input, Type entryType, int length)
    {
        var fields = FieldsOf(entryType).ToArray();
        for (int element = 0; element < length; element++)
            foreach (var field in fields)
            {
                if (field.FieldType.IsValueType)
                {
                    if (element == 0 && field.Name == HashCodeField)
                    {
                        int at = (int)input.BaseStream.Position;
                        BitConverter.GetBytes(input.ReadUInt32() ^ 1).CopyTo(patched, at);
                        continue;
                    }
                    SkipFixed(field.FieldType, input);
                    continue;
                }
                byte tag = input.ReadByte();
                if (tag == TagNull)
                    continue;
                if (tag == TagString)
                {
                    input.ReadString();
                    continue;
                }
                if (tag is not (TagRef or TagType))
                    throw new InvalidDataException($"Unexpected tag {tag} for {field.Name}.");
                input.ReadInt32();
            }
    }

    /// Skips one fixed-width value on the wire.
    private static void SkipFixed(Type type, BinaryReader input)
    {
        int size = WireSize(type);
        if (size < 0)
            throw new NotSupportedException($"{type} is not fixed-width.");
        input.ReadBytes(size);
    }

    private static IEnumerable<FieldInfo> FieldsOf(Type type)
    {
        var chain = new Stack<Type>();
        for (var t = type; t is not null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
            chain.Push(t);
#pragma warning disable SYSLIB0050
        return chain.SelectMany(t => t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(f => !f.IsNotSerialized);
#pragma warning restore SYSLIB0050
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

/// <summary>Renamed-to targets of the type-table splices: the writer's assembly gate refuses test-assembly types, so subclass saves are faked by renaming the root.</summary>
internal sealed class RenamedDictionary : Dictionary<string, int> { }

/// <summary>Renamed-to target of the type-table splices, like <see cref="RenamedDictionary"/>.</summary>
internal sealed class RenamedSet : HashSet<string> { }
