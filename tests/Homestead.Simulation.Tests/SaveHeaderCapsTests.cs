using System.IO.Compression;
using System.Text;
using Homestead.Simulation.Persistence;

namespace Homestead.Simulation.Tests;

[Collection("SaveSlots")]
public class SaveHeaderCapsTests
{
    private static MemoryStream Stream(Action<BinaryWriter> write)
    {
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            write(writer);
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream ArrayStream(int length) => Stream(w =>
    {
        w.Write(1);                    // type table
        w.Write("System.Int32[]");
        w.Write(false);
        w.Write(1);                    // object table
        w.Write(0);
        w.Write((byte)1);              // kind: array
        w.Write(length);
        w.Write((byte)0);              // body: the root, a null
    });

    private static void AssertDamaged(Exception exception)
    {
        var failure = SaveLoadFailure.Of(exception);
        Assert.Equal(SaveProblem.Damaged, failure.Problem);
        Assert.Matches("^HS-2-[0-9A-F]{4}$", failure.Code);
    }

    [Fact]
    public void A_negative_type_count_is_rejected()
    {
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(Stream(w => w.Write(-1))));
        AssertDamaged(e);
    }

    [Fact]
    public void A_negative_object_count_is_rejected()
    {
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(Stream(w =>
        {
            w.Write(0);
            w.Write(-1);
        })));
        AssertDamaged(e);
    }

    [Fact]
    public void A_negative_field_count_is_rejected()
    {
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(Stream(w =>
        {
            w.Write(1);
            w.Write("Corrupted");
            w.Write(true);
            w.Write(-1);
        })));
        AssertDamaged(e);
    }

    [Fact]
    public void A_negative_array_length_is_rejected()
    {
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(ArrayStream(-1)));
        AssertDamaged(e);
    }

    [Fact]
    public void An_array_length_beyond_the_file_is_rejected()
    {
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(ArrayStream(1000)));
        AssertDamaged(e);
    }

    [Fact]
    public void A_huge_type_count_is_rejected_before_allocation()
    {
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(Stream(w => w.Write(int.MaxValue))));
        AssertDamaged(e);
    }

    [Fact]
    public void A_huge_object_count_is_rejected_before_allocation()
    {
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(Stream(w =>
        {
            w.Write(0);
            w.Write(int.MaxValue);
        })));
        AssertDamaged(e);
    }

    [Fact]
    public void A_huge_array_length_is_rejected_before_allocation()
    {
        var e = Assert.Throws<InvalidDataException>(() => Snapshot.Read(ArrayStream(int.MaxValue)));
        AssertDamaged(e);
    }

    [Fact]
    public void A_slot_with_a_huge_object_count_is_damaged()
    {
        SaveSlots.Directory = Path.Combine(Path.GetTempPath(), "homestead-save-caps-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(SaveSlots.Directory);
            using (var file = File.Create(SaveSlots.PathOf(0)))
            {
                var header = new BinaryWriter(file);
                header.Write("HSAV");
                header.Write(1);
                header.Write("""{"Map":"x","People":"Roman","SavedAt":"2026-10-16T22:30:00","Tick":5}""");
                header.Flush();
                using var compressed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
                Stream(w =>
                {
                    w.Write(0);
                    w.Write(int.MaxValue);
                }).CopyTo(compressed);
            }
            var e = Assert.Throws<InvalidDataException>(() => SaveSlots.Load(0));
            AssertDamaged(e);
            Assert.False(SaveSlots.LastLoadStreamed);
        }
        finally
        {
            Directory.Delete(SaveSlots.Directory, recursive: true);
        }
    }

    [Fact]
    public void A_hostile_count_over_the_materialize_limit_stays_damaged_on_the_streaming_path()
    {
        SaveSlots.Directory = Path.Combine(Path.GetTempPath(), "homestead-save-caps-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(SaveSlots.Directory);
            using (var file = File.Create(SaveSlots.PathOf(0)))
            {
                var header = new BinaryWriter(file);
                header.Write("HSAV");
                header.Write(1);
                header.Write("""{"Map":"x","People":"Roman","SavedAt":"2026-10-16T22:30:00","Tick":5}""");
                header.Flush();
                using var compressed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
                Stream(w =>
                {
                    w.Write(0);
                    w.Write(int.MaxValue);
                    // The count is rejected long before the padding; gzip squeezes it to kilobytes on disk.
                    w.Write(new byte[(int)SaveSlots.MaterializeLimit + 65536]);
                }).CopyTo(compressed);
            }
            var e = Assert.Throws<InvalidDataException>(() => SaveSlots.Load(0));
            AssertDamaged(e);
            Assert.True(SaveSlots.LastLoadStreamed);
        }
        finally
        {
            Directory.Delete(SaveSlots.Directory, recursive: true);
        }
    }

    [Fact]
    public void A_truncated_slot_is_damaged()
    {
        SaveSlots.Directory = Path.Combine(Path.GetTempPath(), "homestead-save-caps-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(SaveSlots.Directory);
            var payload = new MemoryStream();
            Snapshot.Write(payload, new Dictionary<string, int> { ["alpha"] = 1 });
            using (var file = File.Create(SaveSlots.PathOf(0)))
            {
                var header = new BinaryWriter(file);
                header.Write("HSAV");
                header.Write(1);
                header.Write("""{"Map":"x","People":"Roman","SavedAt":"2026-10-16T22:30:00","Tick":5}""");
                header.Flush();
                using var compressed = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
                payload.Position = 0;
                payload.CopyTo(compressed);
            }
            var full = File.ReadAllBytes(SaveSlots.PathOf(0));
            // GZip tolerates a missing footer: cut into the compressed payload itself.
            File.WriteAllBytes(SaveSlots.PathOf(0), full[..^60]);
            var e = Assert.ThrowsAny<Exception>(() => SaveSlots.Load(0));
            Assert.True(e is InvalidDataException or EndOfStreamException, $"unexpected {e.GetType().Name}: {e.Message}");
            AssertDamaged(e);
        }
        finally
        {
            Directory.Delete(SaveSlots.Directory, recursive: true);
        }
    }
}
