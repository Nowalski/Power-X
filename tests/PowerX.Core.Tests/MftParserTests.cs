using System.Buffers.Binary;
using FluentAssertions;
using PowerX.Core.Diagnostics.Storage;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Builds NTFS FILE records byte by byte, as they sit on disk (header, attributes,
/// end marker, update sequence array), so the MFT parser can be tested on any OS.</summary>
internal sealed class FileRecordBuilder
{
    private readonly List<byte[]> _attrs = [];
    private ushort _id;
    public int Size = 1024;
    public ushort Flags = 1;
    public ushort Sequence = 1;
    public ulong BaseRef;

    public static ulong Ref(long record, ushort seq = 1) => (ulong)record | ((ulong)seq << 48);
    public static long FileTime(DateTime utc) => utc.ToFileTimeUtc();
    private static int Align8(int v) => (v + 7) & ~7;

    public FileRecordBuilder Dir() { Flags |= 2; return this; }
    public FileRecordBuilder Deleted() { Flags = (ushort)(Flags & ~1); return this; }
    public FileRecordBuilder Extension(ulong baseRef) { BaseRef = baseRef; return this; }

    public FileRecordBuilder StdInfo(DateTime modifiedUtc, uint attributes = 0x20)
    {
        var v = new byte[72];
        long ft = FileTime(modifiedUtc);
        for (int i = 0; i < 4; i++) BinaryPrimitives.WriteInt64LittleEndian(v.AsSpan(i * 8), ft);
        BinaryPrimitives.WriteUInt32LittleEndian(v.AsSpan(32), attributes);
        return Add(Resident(0x10, v));
    }

    public FileRecordBuilder Name(ulong parentRef, string name, byte ns = 1)
    {
        var v = new byte[66 + name.Length * 2];
        BinaryPrimitives.WriteUInt64LittleEndian(v, parentRef);
        v[64] = (byte)name.Length;
        v[65] = ns;
        for (int i = 0; i < name.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(v.AsSpan(66 + 2 * i), name[i]);
        return Add(Resident(0x30, v));
    }

    public FileRecordBuilder ResidentData(int length, string? stream = null)
    {
        var v = new byte[length];
        Array.Fill(v, (byte)0x77);
        return Add(Resident(0x80, v, stream));
    }

    public FileRecordBuilder NonResident(uint type, long real, long allocated, byte[] runs, long startVcn = 0, long lastVcn = 0,
                                         string? stream = null, ushort attrFlags = 0, long? onDisk = null)
    {
        int nameLen = stream?.Length ?? 0;
        int hdr = onDisk is null ? 64 : 72;
        int runOff = Align8(hdr + nameLen * 2);
        int len = Align8(runOff + runs.Length);
        var a = new byte[len];
        BinaryPrimitives.WriteUInt32LittleEndian(a, type);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)len);
        a[8] = 1;
        a[9] = (byte)nameLen;
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(10), (ushort)hdr);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(12), attrFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(14), _id++);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(16), startVcn);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(24), lastVcn);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(32), (ushort)runOff);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(34), (ushort)((attrFlags & 1) != 0 ? 4 : 0));
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(40), allocated);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(48), real);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(56), real);
        if (onDisk is { } d) BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(64), d);
        for (int i = 0; i < nameLen; i++) BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(hdr + 2 * i), stream![i]);
        runs.CopyTo(a, runOff);
        return Add(a);
    }

    public FileRecordBuilder Data(long real, long allocated, long startVcn = 0, string? stream = null, ushort attrFlags = 0, long? onDisk = null) =>
        NonResident(0x80, real, allocated, Runs((onDisk ?? allocated) / 4096, (allocated - (onDisk ?? allocated)) / 4096),
            startVcn, startVcn, stream, attrFlags, onDisk);

    /// <summary>A run list of <paramref name="clusters"/> on disk (4 KB clusters) then
    /// <paramref name="sparse"/> clusters with none.</summary>
    public static byte[] Runs(long clusters, long sparse)
    {
        var r = new List<byte>();
        if (clusters > 0) { r.Add(0x14); r.AddRange(BitConverter.GetBytes((uint)clusters)); r.Add(0x10); }
        if (sparse > 0) { r.Add(0x04); r.AddRange(BitConverter.GetBytes((uint)sparse)); }
        r.Add(0);
        return [.. r];
    }

    public FileRecordBuilder Reparse(uint tag)
    {
        var v = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(v, tag);
        return Add(Resident(0xC0, v));
    }

    public FileRecordBuilder AttrList(params (uint Type, ulong Reference, long StartVcn)[] entries)
    {
        var v = new byte[entries.Length * 32];
        for (int i = 0; i < entries.Length; i++)
        {
            var e = v.AsSpan(i * 32);
            BinaryPrimitives.WriteUInt32LittleEndian(e, entries[i].Type);
            BinaryPrimitives.WriteUInt16LittleEndian(e[4..], 32);
            e[7] = 26;
            BinaryPrimitives.WriteInt64LittleEndian(e[8..], entries[i].StartVcn);
            BinaryPrimitives.WriteUInt64LittleEndian(e[16..], entries[i].Reference);
        }
        return Add(Resident(0x20, v));
    }

    public FileRecordBuilder Raw(byte[] attribute) => Add(attribute);

    private FileRecordBuilder Add(byte[] a) { _attrs.Add(a); return this; }

    private byte[] Resident(uint type, byte[] value, string? name = null)
    {
        int nameLen = name?.Length ?? 0;
        int valueOff = Align8(24 + nameLen * 2);
        int len = Align8(valueOff + value.Length);
        var a = new byte[len];
        BinaryPrimitives.WriteUInt32LittleEndian(a, type);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)len);
        a[9] = (byte)nameLen;
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(10), 24);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(14), _id++);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(16), (uint)value.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(20), (ushort)valueOff);
        for (int i = 0; i < nameLen; i++) BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(24 + 2 * i), name![i]);
        value.CopyTo(a, valueOff);
        return a;
    }

    /// <summary>The record as on disk; with <paramref name="protect"/> false, as in memory after
    /// the fixups (the update sequence array left empty).</summary>
    public byte[] Build(bool protect = true, ushort usn = 0x0A0B)
    {
        var r = new byte[Size];
        "FILE"u8.CopyTo(r);
        int count = Size / 512 + 1;
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(4), 48);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(6), (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(16), Sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(18), 1);
        int first = Align8(48 + 2 * count);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(20), (ushort)first);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(22), Flags);
        BinaryPrimitives.WriteUInt64LittleEndian(r.AsSpan(32), BaseRef);
        int off = first;
        foreach (var a in _attrs) { a.CopyTo(r, off); off += a.Length; }
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(off), 0xFFFFFFFF);
        off += 8;
        if (off > Size) throw new InvalidOperationException("Attributes do not fit the record.");
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(24), (uint)off);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(28), (uint)Size);
        if (!protect) return r;
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(48), usn);
        for (int i = 1; i < count; i++)
        {
            int pos = i * 512 - 2;
            r[48 + 2 * i] = r[pos];
            r[48 + 2 * i + 1] = r[pos + 1];
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(pos), usn);
        }
        return r;
    }
}

public sealed class MftParserTests
{
    private static readonly DateTime When = new(2025, 3, 4, 5, 6, 0, DateTimeKind.Utc);
    private static ulong Ref(long rec, ushort seq = 1) => FileRecordBuilder.Ref(rec, seq);

    private static MftRecordInfo Parse(byte[] rec, uint number = 40, bool details = false)
    {
        var info = new MftRecordInfo();
        MftParser.Parse(rec, number, info, details).Should().BeTrue();
        return info;
    }

    // ---- fixups -------------------------------------------------------------------------------

    [Theory]
    [InlineData(1024)]
    [InlineData(4096)]
    public void Fixups_put_back_the_bytes_the_update_sequence_number_replaced(int size)
    {
        // A long name puts real bytes across the end of the first 512-byte stride.
        var b = new FileRecordBuilder { Size = size }.StdInfo(When).Name(Ref(5), new string('x', 200) + "é" + new string('y', 50));
        byte[] plain = b.Build(protect: false), disk = b.Build();
        disk.AsSpan(510, 2).ToArray().Should().Equal(0x0B, 0x0A);
        plain.AsSpan(510, 2).ToArray().Should().NotEqual(new byte[] { 0x0B, 0x0A });

        MftParser.ApplyFixups(disk).Should().BeTrue();
        int usaEnd = 48 + 2 * (size / 512 + 1);
        disk.AsSpan(usaEnd).ToArray().Should().Equal(plain.AsSpan(usaEnd).ToArray());
        disk.AsSpan(0, 48).ToArray().Should().Equal(plain.AsSpan(0, 48).ToArray());
    }

    [Fact]
    public void A_torn_record_is_rejected()
    {
        var disk = new FileRecordBuilder().StdInfo(When).Name(Ref(5), "a.txt").Build();
        disk[1022] ^= 0xFF;   // the second stride did not get written
        MftParser.Parse(disk, 40, new MftRecordInfo()).Should().BeFalse();
    }

    [Fact]
    public void Bytes_that_are_not_a_file_record_are_rejected_without_throwing()
    {
        MftParser.Parse(new byte[1024], 1, new MftRecordInfo()).Should().BeFalse();
        var garbage = new byte[1024];
        new Random(7).NextBytes(garbage);
        "FILE"u8.CopyTo(garbage);
        MftParser.Parse(garbage, 1, new MftRecordInfo()).Should().BeFalse();
    }

    [Fact]
    public void An_attribute_whose_length_runs_past_the_record_is_rejected()
    {
        var bad = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(bad, 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(4), 4000);   // claims 4000 bytes
        var disk = new FileRecordBuilder().StdInfo(When).Raw(bad).Build();
        MftParser.Parse(disk, 40, new MftRecordInfo()).Should().BeFalse();
    }

    // ---- records ------------------------------------------------------------------------------

    [Fact]
    public void A_deleted_record_parses_as_not_in_use_and_is_ignored()
    {
        var info = Parse(new FileRecordBuilder().Deleted().StdInfo(When).Name(Ref(5), "gone.txt").Data(5000, 8192).Build());
        info.InUse.Should().BeFalse();
        info.Names.Should().BeEmpty();
        var index = new MftIndex(64);
        index.Add(info);
        index.Files.Should().Be(0);
    }

    [Fact]
    public void Standard_information_gives_the_modified_time_and_attributes()
    {
        var info = Parse(new FileRecordBuilder().StdInfo(When, 0x400 | 0x20).Name(Ref(5), "a").Build());
        info.HasStandardInfo.Should().BeTrue();
        DateTime.FromFileTimeUtc(info.Modified).Should().Be(When);
        info.Attributes.Should().Be(0x420u);
    }

    [Fact]
    public void Resident_data_has_its_length_and_takes_no_cluster()
    {
        var info = Parse(new FileRecordBuilder().StdInfo(When).Name(Ref(5), "tiny.txt").ResidentData(123).Build());
        info.HasData.Should().BeTrue();
        info.DataResident.Should().BeTrue();
        info.DataSize.Should().Be(123);
        info.DataAllocated.Should().Be(0);
        info.AllocatedClusters.Should().Be(0);
    }

    [Fact]
    public void Non_resident_data_has_its_real_size_and_clusters()
    {
        var info = Parse(new FileRecordBuilder().StdInfo(When).Name(Ref(5), "big.bin").Data(10_000, 12_288).Build());
        info.HasData.Should().BeTrue();
        info.DataResident.Should().BeFalse();
        info.DataSize.Should().Be(10_000);
        info.DataAllocated.Should().Be(12_288);
    }

    [Theory]
    [InlineData((ushort)0x0001)]   // compressed
    [InlineData((ushort)0x8000)]   // sparse
    public void Compressed_and_sparse_data_count_the_clusters_really_taken(ushort flags)
    {
        var info = Parse(new FileRecordBuilder().StdInfo(When).Name(Ref(5), "packed.dat")
            .Data(60_000, 65_536, attrFlags: flags, onDisk: 16_384).Build());
        info.DataSize.Should().Be(60_000);
        info.DataAllocated.Should().Be(16_384);
    }

    [Fact]
    public void A_named_stream_is_not_the_file_size_but_its_clusters_are_counted_for_metadata()
    {
        var info = Parse(new FileRecordBuilder().StdInfo(When).Name(Ref(5), "f.txt").ResidentData(10)
            .Data(50_000, 53_248, stream: "Zone.Identifier").Build());
        info.DataSize.Should().Be(10);
        info.AllocatedClusters.Should().Be(13);
    }

    [Fact]
    public void A_later_piece_of_data_does_not_carry_the_size()
    {
        var info = Parse(new FileRecordBuilder().Extension(Ref(42)).Data(0, 0, startVcn: 100).Build(), details: true);
        info.HasData.Should().BeFalse();
        info.DataPieces.Should().ContainSingle().Which.StartVcn.Should().Be(100);
        info.BaseRef.Should().Be(Ref(42));
    }

    [Fact]
    public void File_names_keep_parent_namespace_and_text()
    {
        var info = Parse(new FileRecordBuilder().StdInfo(When)
            .Name(Ref(31, 3), "Long File Name.txt", ns: 1)
            .Name(Ref(31, 3), "LONGFI~1.TXT", ns: 2)
            .Name(Ref(30, 2), "posix-Link", ns: 0).Build());
        info.Names.Should().HaveCount(3);
        info.NameOf(info.Names[0]).ToString().Should().Be("Long File Name.txt");
        info.Names[0].ParentRef.Should().Be(Ref(31, 3));
        info.Names[1].Namespace.Should().Be(2);
        info.NameOf(info.Names[2]).ToString().Should().Be("posix-Link");
    }

    [Fact]
    public void The_reparse_tag_is_read()
    {
        Parse(new FileRecordBuilder().Dir().StdInfo(When, 0x410).Name(Ref(5), "j").Reparse(0xA0000003).Build())
            .ReparseTag.Should().Be(0xA0000003);
    }

    [Fact]
    public void An_attribute_list_is_decoded_with_details()
    {
        var info = Parse(new FileRecordBuilder().StdInfo(When).Name(Ref(5), "frag")
            .AttrList((0x10, Ref(43), 0), (0x80, Ref(44, 2), 0), (0x80, Ref(45, 2), 4096)).Build(), details: true);
        info.AttributeList.Should().HaveCount(3);
        info.AttributeList[1].Should().Be(new MftAttrListEntry(0x80, Ref(44, 2), 0, false));
        info.AttributeList[2].StartVcn.Should().Be(4096);
    }

    // ---- run lists ----------------------------------------------------------------------------

    [Fact]
    public void Run_lists_decode_lengths_signed_offsets_and_sparse_runs()
    {
        byte[] runs =
        [
            0x21, 0x18, 0x34, 0x56,         // 0x18 clusters at 0x5634
            0x11, 0x10, 0xF0,               // 0x10 clusters, 16 back: 0x5624
            0x01, 0x05,                     // 5 sparse clusters
            0x32, 0x00, 0x01, 0x00, 0x00, 0x01, // 0x100 clusters, 0x010000 further: 0x15624
            0x31, 0x02, 0x00, 0x00, 0xFF,   // 2 clusters, -0x10000: 0x5624
            0x00,
        ];
        MftParser.DecodeRuns(runs).Should().Equal(
            new MftRun(0x5634, 0x18), new MftRun(0x5624, 0x10), new MftRun(-1, 5),
            new MftRun(0x15624, 0x100), new MftRun(0x5624, 2));
        MftParser.DecodeRuns(runs)[2].Sparse.Should().BeTrue();
    }

    [Fact]
    public void Clusters_are_summed_without_the_sparse_runs()
    {
        MftParser.SumClusters([0x21, 0x18, 0x34, 0x56, 0x01, 0x05, 0x11, 0x10, 0xF0, 0x00]).Should().Be(0x28);
        MftParser.SumClusters([0x21, 0x18]).Should().Be(-1);
    }

    [Theory]
    [InlineData(new byte[] { 0x21, 0x18 })]                 // cut short
    [InlineData(new byte[] { 0x11, 0x01, 0x10 })]           // no terminator
    [InlineData(new byte[] { 0x11, 0x01, 0x80, 0x00 })]     // before the start of the volume
    [InlineData(new byte[] { 0x10, 0x05, 0x00 })]           // no length bytes
    public void Malformed_run_lists_throw(byte[] runs)
    {
        var act = () => MftParser.DecodeRuns(runs);
        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Run_lists_are_kept_for_the_mft_record()
    {
        var info = Parse(new FileRecordBuilder().StdInfo(When).Name(Ref(5), "$MFT")
            .NonResident(0x80, 1 << 20, 1 << 20, [0x21, 0x80, 0x00, 0x10, 0x00]).Build(), 0, details: true);
        info.DataPieces.Should().ContainSingle();
        info.DataPieces[0].Runs.Should().Equal(new MftRun(0x1000, 0x80));
    }

    // ---- the tree -----------------------------------------------------------------------------

    /// <summary>A small volume: the NTFS system files, a profile with a long name and its DOS
    /// alias, a hard link, a file spread over an extension record, a junction, OneDrive with an
    /// online-only file, a deleted file and an orphan.</summary>
    private static MftIndex Volume()
    {
        var recs = new List<(uint, byte[])>
        {
            (0, new FileRecordBuilder().StdInfo(When, 0x6).Name(Ref(5, 5), "$MFT", 3)
                .Data(1 << 20, 1 << 20).NonResident(0xB0, 4096, 4096, [0x11, 0x01, 0x20, 0x00]).Build()),
            (5, new FileRecordBuilder { Sequence = 5 }.Dir().StdInfo(When, 0x16).Name(Ref(5, 5), ".", 3)
                .NonResident(0xA0, 4096, 4096, [0x11, 0x01, 0x30, 0x00], stream: "$I30").Build()),
            (8, new FileRecordBuilder().StdInfo(When, 0x6).Name(Ref(5, 5), "$BadClus", 3).ResidentData(0)
                .Data(1L << 30, 1L << 30, stream: "$Bad", attrFlags: 0x8000, onDisk: 0).Build()),
            (11, new FileRecordBuilder().Dir().StdInfo(When, 0x6).Name(Ref(5, 5), "$Extend", 3).Build()),
            (25, new FileRecordBuilder().StdInfo(When, 0x6).Name(Ref(11), "$UsnJrnl", 3)
                .Data(1L << 32, 1L << 32, stream: "$J", attrFlags: 0x8000, onDisk: 8 << 20).Build()),
            (30, new FileRecordBuilder().Dir().StdInfo(When, 0x10).Name(Ref(5, 5), "Users", 3)
                .NonResident(0xA0, 8192, 8192, [0x11, 0x02, 0x40, 0x00], stream: "$I30").Build()),
            (31, new FileRecordBuilder { Sequence = 3 }.Dir().StdInfo(When, 0x10).Name(Ref(30), "alice", 3).Build()),
            (32, new FileRecordBuilder().StdInfo(When).Name(Ref(31, 3), "big.bin", 3).Data(10_000, 12_288).Build()),
            (33, new FileRecordBuilder().StdInfo(When).Name(Ref(31, 3), "Long File Name.txt", 1)
                .Name(Ref(31, 3), "LONGFI~1.TXT", 2).ResidentData(100).Build()),
            (34, new FileRecordBuilder().StdInfo(When).Name(Ref(31, 3), "shared.dll", 1).Name(Ref(30), "shared-link.dll", 0)
                .Data(7_000, 8_192).Build()),
            (35, new FileRecordBuilder().Dir().StdInfo(When, 0x410).Name(Ref(5, 5), "Documents and Settings", 3).Reparse(0xA0000003).Build()),
            (37, new FileRecordBuilder().Dir().StdInfo(When, 0x410).Name(Ref(31, 3), "OneDrive", 3).Reparse(0x9000701A).Build()),
            (38, new FileRecordBuilder().StdInfo(When, 0x400000 | 0x400).Name(Ref(37), "cloud.mp4", 3)
                .Data(5_000, 0, attrFlags: 0x8000, onDisk: 0).Build()),
            (39, new FileRecordBuilder().StdInfo(When, 0x400).Name(Ref(37), "here.docx", 3).Data(2_000, 4_096).Build()),
            // A placeholder with no clusters (cloud tag, no attribute bit) is online-only too.
            (46, new FileRecordBuilder().StdInfo(When, 0x400).Name(Ref(37), "placeholder.zip", 3).Reparse(0x9000001A)
                .Data(3_000, 0, attrFlags: 0x8000, onDisk: 0).Build()),
            // Compressed by Windows (WOF): main stream sparse and empty, content in WofCompressedData.
            (48, new FileRecordBuilder().StdInfo(When, 0x400 | 0x20).Name(Ref(30), "compact.exe", 3).Reparse(0x80000017)
                .Data(100_000, 102_400, attrFlags: 0x8000, onDisk: 0).Data(40_000, 40_960, stream: "WofCompressedData").Build()),
            // 0x40000 in $STANDARD_INFORMATION means "has extended attributes" (driver files), not a cloud file.
            (47, new FileRecordBuilder().StdInfo(When, 0x40000 | 0x20).Name(Ref(31, 3), "driver.sys", 3).Data(50_000, 53_248).Build()),
            (40, new FileRecordBuilder().Deleted().StdInfo(When).Name(Ref(31, 3), "deleted.txt", 3).Data(9_999, 12_288).Build()),
            (41, new FileRecordBuilder().StdInfo(When).Name(Ref(31, 9), "orphan.txt", 3).Data(1_234, 4_096).Build()),
            // frag.dat's data lives in extension record 44, which comes first in the table order here.
            (44, new FileRecordBuilder().Extension(Ref(43)).Data(1_000_000, 1_003_520).Build()),
            (43, new FileRecordBuilder().StdInfo(When).Name(Ref(31, 3), "frag.dat", 3)
                .AttrList((0x10, Ref(43), 0), (0x30, Ref(43), 0), (0x80, Ref(44), 0)).Build()),
            (45, new FileRecordBuilder().StdInfo(When, 0x800).Name(Ref(31, 3), "packed.log", 3)
                .Data(60_000, 65_536, attrFlags: 1, onDisk: 16_384).Build()),
        };
        var index = new MftIndex(64);
        var info = new MftRecordInfo();
        foreach (var (n, bytes) in recs)
            if (MftParser.Parse(bytes, n, info)) index.Add(info);
        return index;
    }

    private static StorageItem Child(StorageTree t, int dir, string name) =>
        t.Children(dir).Single(c => c.Name == name);

    [Fact]
    public void The_tree_lists_user_folders_and_puts_ntfs_system_files_apart()
    {
        var t = Volume().Build(@"C:\", null, 4096);

        t.Children(StorageTree.Root).Select(c => c.Name).Should().BeEquivalentTo(["Users", MftIndex.MetadataFolderName]);
        t.SkippedLinks.Should().Be(1);   // the junction
        t.MetadataFolder.Should().BeGreaterThan(0);

        var meta = t.Folder(t.MetadataFolder);
        meta.Name.Should().Be(MftIndex.MetadataFolderName);
        Child(t, t.MetadataFolder, "$MFT").Size.Should().Be((1 << 20) + 4096);   // $DATA and its $BITMAP
        Child(t, t.MetadataFolder, "$BadClus").Size.Should().Be(0);              // sparse: no clusters
        Child(t, t.MetadataFolder, MftIndex.FolderIndexesName).Size.Should().Be(8192 + 4096);   // Users + root
        var extend = Child(t, t.MetadataFolder, "$Extend");
        Child(t, extend.Index, "$UsnJrnl").Size.Should().Be(8 << 20);
        meta.Size.Should().Be((1 << 20) + 4096 + 8192 + 4096 + (8 << 20));
    }

    [Fact]
    public void Files_carry_their_sizes_names_and_times()
    {
        var t = Volume().Build(@"C:\", null, 4096);
        int alice = t.FindFolder(@"C:\Users\alice")!.Value;
        var names = t.Children(alice).Select(c => c.Name).ToList();
        names.Should().BeEquivalentTo(["frag.dat", "driver.sys", "packed.log", "big.bin", "shared.dll", "OneDrive", "Long File Name.txt"]);
        names.Should().NotContain("LONGFI~1.TXT").And.NotContain("deleted.txt").And.NotContain("orphan.txt");

        Child(t, alice, "big.bin").Should().Match<StorageItem>(f => f.Size == 10_000 && f.Allocated == 12_288 && f.LastWriteUtc == When);
        Child(t, alice, "Long File Name.txt").Allocated.Should().Be(0);   // inside the MFT record
        Child(t, alice, "frag.dat").Size.Should().Be(1_000_000);          // from the extension record
        Child(t, alice, "packed.log").Allocated.Should().Be(16_384);
        Child(t, alice, "frag.dat").Allocated.Should().Be(1_003_520);
        t.Folder(alice).LastWriteUtc.Should().Be(When);
    }

    [Fact]
    public void Hard_links_are_listed_once_per_name_like_the_folder_walk()
    {
        var t = Volume().Build(@"C:\", null, 4096);
        int users = t.FindFolder(@"C:\Users")!.Value;
        Child(t, users, "shared-link.dll").Size.Should().Be(7_000);
        var wof = Child(t, users, "compact.exe");
        wof.Size.Should().Be(100_000);
        wof.Allocated.Should().Be(40_960);   // the compressed stream is what takes the space
        Child(t, t.FindFolder(@"C:\Users\alice")!.Value, "shared.dll").Size.Should().Be(7_000);
    }

    [Fact]
    public void A_cloud_folder_is_followed_and_online_only_files_kept_apart()
    {
        var t = Volume().Build(@"C:\", null, 4096);
        var od = t.Find(@"C:\Users\alice\OneDrive")!;
        od.Size.Should().Be(2_000);
        od.OnlineOnly.Should().Be(5_000 + 3_000);
        Child(t, od.Index, "placeholder.zip").IsOnlineOnly.Should().BeTrue();
        Child(t, od.Index, "here.docx").IsOnlineOnly.Should().BeFalse();
        var driver = Child(t, t.FindFolder(@"C:\Users\alice")!.Value, "driver.sys");
        driver.IsOnlineOnly.Should().BeFalse();
        driver.Size.Should().Be(50_000);
        Child(t, od.Index, "cloud.mp4").IsOnlineOnly.Should().BeTrue();
        Child(t, od.Index, "cloud.mp4").Allocated.Should().Be(0);
    }

    [Fact]
    public void Totals_add_up_and_orphans_are_counted()
    {
        var index = Volume();
        var t = index.Build(@"C:\", null, 4096);
        long user = 10_000 + 100 + 7_000 * 2 + 2_000 + 1_000_000 + 60_000 + 50_000 + 100_000;
        long meta = (1 << 20) + 4096 + 8192 + 4096 + (8 << 20);
        t.Folder(StorageTree.Root).Size.Should().Be(user + meta);
        t.Folder(StorageTree.Root).OnlineOnly.Should().Be(8_000);
        index.Orphans.Should().Be(1);
        t.Complete.Should().BeTrue();
    }

    [Fact]
    public void A_folder_on_the_volume_can_be_the_root()
    {
        var t = Volume().Build(@"C:\Users\alice", @"Users\alice", 4096);
        t.RootPath.Should().Be(@"C:\Users\alice");
        t.MetadataFolder.Should().Be(-1);
        t.Folder(StorageTree.Root).Size.Should().Be(10_000 + 100 + 7_000 + 2_000 + 1_000_000 + 60_000 + 50_000);
        t.PathOfFile(t.Children(StorageTree.Root).First(c => c.Name == "big.bin").Index).Should().Be(@"C:\Users\alice\big.bin");

        var act = () => Volume().Build(@"C:\nope", "nope", 4096);
        act.Should().Throw<DirectoryNotFoundException>();
    }

    [Fact]
    public void Ntfs_system_files_are_never_offered_as_old_or_duplicate()
    {
        var t = Volume().Build(@"C:\", null, 4096);
        t.OldFiles(StorageTree.Root, 1, 0, 100, When.AddYears(2)).Should().NotContain(f => f.Name.StartsWith('$'));
        t.OldFiles(StorageTree.Root, 1, 0, 100, When.AddYears(2)).Should().Contain(f => f.Name == "big.bin");
        t.DuplicateCandidates(StorageTree.Root, 1).Should().NotContain(c => c.Path.Contains(MftIndex.MetadataFolderName));
    }

    [Fact]
    public void The_metadata_folder_cannot_be_sent_to_the_recycle_bin()
    {
        StorageSafety.WhyNotRemovable(@"C:\" + MftIndex.MetadataFolderName + @"\$MFT", new ProtectedFolders([], []))
            .Should().NotBeNull();
    }
}
