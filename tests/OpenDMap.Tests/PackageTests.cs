using System.IO.Compression;
using System.Text;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Packages and archives, also damaged ones.</summary>
public sealed class PackageTests
{
    [Fact]
    public void Package_name_numbers_ignore_case_and_slashes() =>
        Assert.Equal(WdfPackage.NameNumber("data/map/a.dds"), WdfPackage.NameNumber("Data\\Map\\A.DDS"));

    [Fact]
    public void Later_packages_unpack_plain_and_packed_files()
    {
        using var folder = new TestFolder();
        byte[] plain = [1, 2, 3, 4, 5], big = [.. Enumerable.Range(0, 5000).Select(i => (byte)(i / 50))];
        var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true))
            z.Write(big);
        File.WriteAllBytes(folder.In("a.tpd"), [.. plain, .. packed.ToArray()]);
        var w = new ByteWriter();
        w.Bytes("NetDragonDatPkg"u8);
        w.Bytes(new byte[17]);
        w.I32(40);
        w.I32(2);
        Entry("Data\\Plain.bin", plain.Length, plain.Length, 0);
        Entry("data/big.bin", big.Length, (int)packed.Length, plain.Length);
        File.WriteAllBytes(folder.In("a.tpi"), w.ToArray());
        using (var package = new TpiPackage(folder.In("a.tpi")))
        {
            Assert.Equal(plain, package.Read("data/plain.bin"));
            Assert.Equal(big, package.Read("DATA/BIG.BIN"));
            Assert.Null(package.Read("data/none"));
        }
        byte[] damaged = [.. plain, .. packed.ToArray()];
        damaged.AsSpan(plain.Length + 2).Fill(0xFF);
        File.WriteAllBytes(folder.In("a.tpd"), damaged);
        using (var package = new TpiPackage(folder.In("a.tpi")))
        {
            Assert.Equal(plain, package.Read("data/plain.bin"));
            Assert.Contains("data/big.bin", Assert.Throws<GameFileException>(() => package.Read("data/big.bin")).Message);
        }

        void Entry(string name, int size, int stored, int offset)
        {
            w.U8((byte)name.Length);
            w.Bytes(Encoding.ASCII.GetBytes(name));
            w.U16(1);
            w.I32(size);
            w.I32(stored);
            w.I32(stored); w.I32(size); w.I32(offset);
        }
    }

    /// <summary>What a damaged list says about size and place must not end the program.</summary>
    [Fact]
    public void Packages_with_impossible_sizes_are_refused()
    {
        using var folder = new TestFolder();
        foreach (var (offset, size) in ((uint, uint)[])[(28, 0xFFFFFFF0), (28, 1), (0xFFFFFFF0, 100)])
        {
            var w = new ByteWriter();
            w.Bytes("PFDW"u8);
            w.I32(1);
            w.I32(12);
            foreach (uint value in (uint[])[WdfPackage.NameNumber("map/map/plain.DMap"), offset, size, 0])
                w.U32(value);
            File.WriteAllBytes(folder.In("a.wdf"), w.ToArray());
            using var wdf = new WdfPackage(folder.In("a.wdf"));
            Assert.Contains("a.wdf", Assert.Throws<GameFileException>(() => wdf.Read("map/map/plain.DMap")).Message);

            w = new ByteWriter();
            w.Bytes("NetDragonDatPkg"u8);
            w.Bytes(new byte[17]);
            w.I32(40);
            w.I32(1);
            w.U8(1);
            w.Bytes("a"u8);
            w.U16(1);
            foreach (uint value in (uint[])[size, size, size, size, offset])
                w.U32(value);
            File.WriteAllBytes(folder.In("a.tpi"), w.ToArray());
            File.WriteAllBytes(folder.In("a.tpd"), new byte[28]);
            using var tpi = new TpiPackage(folder.In("a.tpi"));
            Assert.Throws<GameFileException>(() => tpi.Read("a"));
        }
    }

    /// <summary>
    /// Cut off anywhere or with any byte changed, an archive gives a map or a <see cref="GameFileException"/>, nothing else.
    /// </summary>
    [Fact]
    public void A_damaged_archive_is_refused_in_our_own_words()
    {
        byte[] whole = TinyClient.SevenZip(MapBytes.Of(1004), "a.DMap");
        Assert.Equal(MapBytes.Of(1004), PackedMap.Unpack(whole));
        int refused = 0;
        for (int i = 0; i < whole.Length; i++)
        {
            byte[] changed = [.. whole];
            changed[i] ^= 0xFF;
            foreach (byte[] data in (byte[][])[whole[..i], changed])
                try
                {
                    PackedMap.Unpack(data, "a.7z");
                }
                catch (GameFileException e)
                {
                    Assert.StartsWith("a.7z: the archive ", e.Message);
                    refused++;
                }
        }
        Assert.True(refused > whole.Length, $"only {refused} were refused");
    }
}
