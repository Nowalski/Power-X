using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace PowerX.Core.Diagnostics.Storage;

/// <summary>One run of a non-resident attribute: <see cref="Length"/> clusters starting at
/// <see cref="Lcn"/>, or a sparse run (no clusters on disk) when <see cref="Lcn"/> is -1.</summary>
internal readonly record struct MftRun(long Lcn, long Length)
{
    public bool Sparse => Lcn < 0;
}

/// <summary>A <c>$FILE_NAME</c> attribute: the parent folder's file reference (record number in
/// the low 48 bits, sequence number in the high 16), the namespace (0 POSIX, 1 Win32, 2 DOS,
/// 3 Win32 and DOS) and where the name sits in <see cref="MftRecordInfo.NameChars"/>.</summary>
internal readonly record struct MftName(ulong ParentRef, byte Namespace, int Start, int Length);

/// <summary>An <c>$ATTRIBUTE_LIST</c> entry: which record holds (part of) an attribute.</summary>
internal readonly record struct MftAttrListEntry(uint Type, ulong Reference, long StartVcn, bool Named);

/// <summary>What <see cref="MftParser.Parse"/> read from one FILE record. Reused from record to
/// record so that parsing allocates nothing.</summary>
internal sealed class MftRecordInfo
{
    public uint Record;
    public bool InUse, IsDirectory;
    /// <summary>0 for a base record; for an extension record, the file reference of its base.</summary>
    public ulong BaseRef;
    public ushort Sequence;
    public bool HasStandardInfo;
    /// <summary>Last write time from <c>$STANDARD_INFORMATION</c>, as a FILETIME.</summary>
    public long Modified;
    public uint Attributes;
    /// <summary>The unnamed <c>$DATA</c> stream (the file's content) was found in this record.</summary>
    public bool HasData;
    public long DataSize, DataAllocated;
    public bool DataResident;
    /// <summary>Clusters taken by every non-resident attribute piece in this record (all streams,
    /// folder indexes, bitmaps), counted from the run lists (sparse runs take none): the real
    /// cost of an NTFS metadata file or a folder index.</summary>
    public long AllocatedClusters;
    public uint ReparseTag;
    public readonly List<MftName> Names = new(2);
    public char[] NameChars = new char[512];
    public int NameCharsUsed;

    // Only with details: true (the $MFT's own record, and tests).
    public readonly List<(long StartVcn, List<MftRun> Runs)> DataPieces = [];
    public readonly List<MftAttrListEntry> AttributeList = [];
    public List<MftRun>? AttributeListRuns;
    public long AttributeListSize;

    public ReadOnlySpan<char> NameOf(in MftName n) => NameChars.AsSpan(n.Start, n.Length);

    internal void Reset(uint record)
    {
        Record = record;
        InUse = IsDirectory = HasStandardInfo = HasData = DataResident = false;
        BaseRef = 0; Sequence = 0; Modified = 0; Attributes = 0;
        DataSize = DataAllocated = AllocatedClusters = 0; ReparseTag = 0;
        Names.Clear(); NameCharsUsed = 0;
        DataPieces.Clear(); AttributeList.Clear(); AttributeListRuns = null; AttributeListSize = 0;
    }
}

/// <summary>
/// Reads NTFS FILE records (the entries of the Master File Table) from bytes: no I/O, so every
/// rule here is unit-tested on any OS with records built in the test. See <see cref="MftScan"/>
/// for where the bytes come from and docs/DECISIONS.md D-049 for the choices.
/// <para>
/// A record is: a 48-byte header ("FILE", update sequence array, flags in use / directory, the
/// base record for an extension record), then attributes until 0xFFFFFFFF. Only what the Storage
/// explorer needs is read: <c>$STANDARD_INFORMATION</c> (modified time, attributes),
/// <c>$FILE_NAME</c> (parent and name, one per hard link and namespace), the unnamed
/// <c>$DATA</c> (size and clusters, resident or not), <c>$REPARSE_POINT</c> (the tag) and, on
/// request, the run lists and <c>$ATTRIBUTE_LIST</c>. A record that does not hold together
/// (torn write, bad offsets) is rejected, never trusted.
/// </para>
/// </summary>
internal static class MftParser
{
    public const uint StandardInformation = 0x10, AttributeListType = 0x20, FileName = 0x30, Data = 0x80,
        IndexAllocation = 0xA0, ReparsePoint = 0xC0, End = 0xFFFFFFFF;

    public const ulong RecordMask = 0x0000_FFFF_FFFF_FFFF;

    private const int FixupStride = 512;   // NTFS protects every 512 bytes, whatever the sector size

    private static ushort U16(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt16LittleEndian(s[o..]);
    private static uint U32(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt32LittleEndian(s[o..]);
    private static long I64(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadInt64LittleEndian(s[o..]);
    private static ulong U64(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt64LittleEndian(s[o..]);

    /// <summary>Whether the bytes start like a FILE record (cheap pre-check before parsing).</summary>
    public static bool LooksLikeRecord(ReadOnlySpan<byte> rec) =>
        rec.Length >= 48 && rec[0] == (byte)'F' && rec[1] == (byte)'I' && rec[2] == (byte)'L' && rec[3] == (byte)'E';

    /// <summary>
    /// Undo the update sequence protection in place: the last two bytes of every 512-byte stride
    /// were replaced on disk by the update sequence number, and the real bytes kept in the array.
    /// Returns false when a stride does not carry the number (a torn write): the record is not
    /// to be trusted.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // hot from the first record: no slow first tier
    public static bool ApplyFixups(Span<byte> rec)
    {
        if (rec.Length < 48) return false;
        int usaOffset = U16(rec, 4), usaCount = U16(rec, 6);
        if (usaCount < 2 || usaOffset < 42 || usaOffset + usaCount * 2 > rec.Length || (usaCount - 1) * FixupStride > rec.Length)
            return false;
        ushort usn = U16(rec, usaOffset);
        for (int i = 1; i < usaCount; i++)
        {
            int pos = i * FixupStride - 2;
            if (U16(rec, pos) != usn) return false;
            rec[pos] = rec[usaOffset + 2 * i];
            rec[pos + 1] = rec[usaOffset + 2 * i + 1];
        }
        return true;
    }

    /// <summary>
    /// Decode a run list: each run is a header byte (low nibble: bytes of length, high nibble:
    /// bytes of offset), the length in clusters, then the start as a signed offset from the
    /// previous run's start. No offset bytes means a sparse run. Ends at a 0 header.
    /// </summary>
    /// <exception cref="InvalidDataException">The list is malformed.</exception>
    public static List<MftRun> DecodeRuns(ReadOnlySpan<byte> s)
    {
        var runs = new List<MftRun>();
        long lcn = 0;
        int i = 0;
        while (i < s.Length)
        {
            byte h = s[i++];
            if (h == 0) return runs;
            int lenSize = h & 0x0F, offSize = h >> 4;
            if (lenSize is 0 or > 8 || offSize > 8 || i + lenSize + offSize > s.Length)
                throw new InvalidDataException("Malformed NTFS run list.");
            long length = (long)ReadUnsigned(s.Slice(i, lenSize));
            i += lenSize;
            if (length <= 0) throw new InvalidDataException("Malformed NTFS run list.");
            if (offSize == 0)
            {
                runs.Add(new MftRun(-1, length));
                continue;
            }
            lcn += ReadSigned(s.Slice(i, offSize));
            i += offSize;
            if (lcn < 0) throw new InvalidDataException("NTFS run list points before the volume.");
            runs.Add(new MftRun(lcn, length));
        }
        throw new InvalidDataException("NTFS run list is not terminated.");
    }

    /// <summary>Clusters on disk in a run list (sparse runs not counted), without allocating;
    /// -1 when the list is malformed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // hot from the first record: no slow first tier
    public static long SumClusters(ReadOnlySpan<byte> s)
    {
        long total = 0;
        int i = 0;
        while (i < s.Length)
        {
            byte h = s[i++];
            if (h == 0) return total;
            int lenSize = h & 0x0F, offSize = h >> 4;
            if (lenSize is 0 or > 8 || offSize > 8 || i + lenSize + offSize > s.Length) return -1;
            long length = (long)ReadUnsigned(s.Slice(i, lenSize));
            if (length < 0) return -1;
            if (offSize != 0) total += length;
            i += lenSize + offSize;
        }
        return -1;
    }

    private static ulong ReadUnsigned(ReadOnlySpan<byte> b)
    {
        ulong v = 0;
        for (int k = b.Length - 1; k >= 0; k--) v = (v << 8) | b[k];
        return v;
    }

    private static long ReadSigned(ReadOnlySpan<byte> b)
    {
        ulong v = ReadUnsigned(b);
        int bits = b.Length * 8;
        if (bits < 64 && (b[^1] & 0x80) != 0) v |= ulong.MaxValue << bits;   // sign-extend
        return (long)v;
    }

    /// <summary>
    /// Parse one FILE record (fixups are applied in place). Returns false when the record is not
    /// a valid FILE record; true otherwise, with <paramref name="info"/> filled. A record that is
    /// not in use returns true with <see cref="MftRecordInfo.InUse"/> false and nothing else read.
    /// With <paramref name="details"/> the unnamed $DATA run lists and the attribute list are
    /// kept too (for the $MFT's own record).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // hot from the first record: no slow first tier
    public static bool Parse(Span<byte> rec, uint number, MftRecordInfo info, bool details = false)
    {
        info.Reset(number);
        if (!LooksLikeRecord(rec) || !ApplyFixups(rec)) return false;
        ushort flags = U16(rec, 22);
        info.Sequence = U16(rec, 16);
        info.BaseRef = U64(rec, 32);
        info.InUse = (flags & 0x01) != 0;
        info.IsDirectory = (flags & 0x02) != 0;
        if (!info.InUse) return true;

        int used = (int)Math.Min(U32(rec, 24), (uint)rec.Length);
        int off = U16(rec, 20);
        if (off < 42 || off >= used) return false;
        while (off + 8 <= used)
        {
            uint type = U32(rec, off);
            if (type == End) return true;
            int len = (int)Math.Min(U32(rec, off + 4), int.MaxValue);
            if (len < 24 || (len & 7) != 0 || off + len > used) return false;
            var a = rec.Slice(off, len);
            byte nameLen = a[9];
            if (a[8] == 0)
            {
                int vlen = (int)Math.Min(U32(a, 16), int.MaxValue), voff = U16(a, 20);
                if (voff > len || vlen > len - voff) return false;
                if (!ResidentValue(type, nameLen, a.Slice(voff, vlen), info, details)) return false;
            }
            else
            {
                if (len < 64) return false;
                long startVcn = I64(a, 16);
                int runOffset = U16(a, 32);
                ushort attrFlags = U16(a, 12);
                long allocated = I64(a, 40), real = I64(a, 48);
                if (allocated < 0 || real < 0) return false;
                // A compressed or sparse attribute carries a 9th field: the clusters really taken.
                long onDisk = (attrFlags & 0x8001) != 0 && len >= 72 ? I64(a, 64) : allocated;
                if (onDisk < 0) return false;
                if (runOffset < len) info.AllocatedClusters += Math.Max(0, SumClusters(a[runOffset..]));
                if (type == Data && nameLen == 0)
                {
                    if (startVcn == 0)
                    {
                        info.HasData = true;
                        info.DataSize = real;
                        info.DataAllocated = onDisk;
                        info.DataResident = false;
                    }
                    if (details)
                    {
                        if (runOffset >= len) return false;
                        info.DataPieces.Add((startVcn, DecodeRuns(a[runOffset..])));
                    }
                }
                else if (type == AttributeListType && details)
                {
                    if (runOffset >= len) return false;
                    info.AttributeListRuns = DecodeRuns(a[runOffset..]);
                    info.AttributeListSize = real;
                }
            }
            off += len;
        }
        return false;   // no end marker inside the used part
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool ResidentValue(uint type, byte nameLen, ReadOnlySpan<byte> v, MftRecordInfo info, bool details)
    {
        switch (type)
        {
            case StandardInformation:
                if (v.Length < 36) return false;
                info.HasStandardInfo = true;
                info.Modified = I64(v, 8);
                info.Attributes = U32(v, 32);
                return true;
            case FileName:
                return ReadFileName(v, info);
            case Data when nameLen == 0:
                info.HasData = true;
                info.DataSize = v.Length;
                info.DataAllocated = 0;   // lives inside the MFT record: no cluster of its own
                info.DataResident = true;
                return true;
            case ReparsePoint:
                if (v.Length >= 4) info.ReparseTag = U32(v, 0);
                return true;
            case AttributeListType when details:
                return ReadAttributeList(v, info.AttributeList);
            default:
                return true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool ReadFileName(ReadOnlySpan<byte> v, MftRecordInfo info)
    {
        if (v.Length < 66) return false;
        int n = v[64];
        if (66 + n * 2 > v.Length) return false;
        if (info.NameCharsUsed + n > info.NameChars.Length)
            Array.Resize(ref info.NameChars, Math.Max(info.NameChars.Length * 2, info.NameCharsUsed + n));
        var dest = info.NameChars.AsSpan(info.NameCharsUsed, n);
        for (int k = 0; k < n; k++) dest[k] = (char)U16(v, 66 + 2 * k);
        info.Names.Add(new MftName(U64(v, 0), v[65], info.NameCharsUsed, n));
        info.NameCharsUsed += n;
        return true;
    }

    /// <summary>A one-line-per-attribute description of a record, for diagnosing a mismatch.</summary>
    public static string Describe(Span<byte> rec)
    {
        if (!LooksLikeRecord(rec) || !ApplyFixups(rec)) return "not a valid FILE record";
        var sb = new StringBuilder();
        sb.Append($"flags={U16(rec, 22):X} seq={U16(rec, 16)} base={U64(rec, 32) & RecordMask} used={U32(rec, 24)} size={rec.Length}");
        int used = (int)Math.Min(U32(rec, 24), (uint)rec.Length), off = U16(rec, 20);
        while (off + 8 <= used)
        {
            uint type = U32(rec, off);
            if (type == End) break;
            int len = (int)Math.Min(U32(rec, off + 4), int.MaxValue);
            if (len < 24 || off + len > used) { sb.Append(" | bad attribute"); break; }
            var a = rec.Slice(off, len);
            int nameLen = a[9], nameOff = U16(a, 10);
            string name = nameLen > 0 && nameOff + nameLen * 2 <= len
                ? new string(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(a.Slice(nameOff, nameLen * 2)))
                : "";
            sb.Append($" | 0x{type:X} '{name}' fl={U16(a, 12):X}");
            if (a[8] == 0)
            {
                int vlen = (int)U32(a, 16), voff = U16(a, 20);
                sb.Append($" res len={vlen}");
                if (voff + vlen > len) continue;
                var v = a.Slice(voff, vlen);
                if (type == StandardInformation && vlen >= 36) sb.Append($" attrs={U32(v, 32):X}");
                if (type == FileName && vlen >= 66)
                    sb.Append($" ns={v[65]} parent={U64(v, 0) & RecordMask} alloc={I64(v, 40)} real={I64(v, 48)} fnflags={U32(v, 56):X}");
                if (type == ReparsePoint && vlen >= 4) sb.Append($" tag={U32(v, 0):X}");
                if (type == AttributeListType)
                {
                    var list = new List<MftAttrListEntry>();
                    ReadAttributeList(v, list);
                    foreach (var e in list) sb.Append($" [0x{e.Type:X} rec={e.Reference & RecordMask} vcn={e.StartVcn}]");
                }
            }
            else if (len >= 64)
            {
                int ro = U16(a, 32);
                sb.Append($" nonres vcn={I64(a, 16)}..{I64(a, 24)} alloc={I64(a, 40)} real={I64(a, 48)} init={I64(a, 56)}");
                if (len >= 72 && (U16(a, 12) & 0x8001) != 0) sb.Append($" ondisk={I64(a, 64)}");
                if (ro < len) sb.Append($" clusters={SumClusters(a[ro..])}");
            }
            off += len;
        }
        return sb.ToString();
    }

    /// <summary>Decode the entries of an attribute list (resident value or the bytes read from its runs).</summary>
    public static bool ReadAttributeList(ReadOnlySpan<byte> v, List<MftAttrListEntry> into)
    {
        int o = 0;
        while (o + 26 <= v.Length)
        {
            uint type = U32(v, o);
            int len = U16(v, o + 4);
            if (type == End || len == 0) break;
            if (len < 26 || o + len > v.Length) return false;
            into.Add(new MftAttrListEntry(type, U64(v, o + 16), I64(v, o + 8), v[o + 6] != 0));
            o += len;
        }
        return true;
    }
}

/// <summary>
/// Everything learned from the MFT, by record number, built up record by record (in any order:
/// an extension record may come before or after its base) and then turned into a
/// <see cref="StorageTree"/> by <see cref="Build"/>. Parallel arrays, so a drive with millions of
/// records costs some 40 bytes a record plus the names (UTF-8), and nothing per record is an object.
/// </summary>
internal sealed class MftIndex
{
    public const int RootRecord = 5, ExtendRecord = 11, FirstUserRecord = 24;
    public const string MetadataFolderName = "<NTFS metadata>";
    public const string FolderIndexesName = "Folder indexes";
    // In $STANDARD_INFORMATION, 0x40000 is NTFS's "has extended attributes" bit (driver files
    // carry code-integrity EAs), not RecallOnOpen as a directory listing reports it, so it says
    // nothing about cloud files here. Offline and RecallOnDataAccess do.
    private const uint AttrReparse = 0x400, CloudOffline = 0x1000 | 0x400000;
    private const byte InUse = 1, Dir = 2, Resident = 4;

    private readonly int _count;
    private readonly long[] _size, _alloc, _meta;   // _meta in clusters
    private readonly int[] _modified;
    private readonly uint[] _attrs;
    private readonly ushort[] _seq;
    private readonly byte[] _flags;
    private readonly Dictionary<int, uint> _tags = [];
    private readonly NamePool _pool = new();
    private int[] _nRec = new int[1024];
    private ulong[] _nParent = new ulong[1024];
    private int[] _nId = new int[1024];
    private ushort[] _nLen = new ushort[1024];
    private int _names;

    public MftIndex(long records)
    {
        if (records is <= 0 or > int.MaxValue - 1) throw new ArgumentOutOfRangeException(nameof(records));
        _count = (int)records;
        _size = new long[_count];
        _alloc = new long[_count];
        _meta = new long[_count];
        _modified = new int[_count];
        _attrs = new uint[_count];
        _seq = new ushort[_count];
        _flags = new byte[_count];
    }

    public int Count => _count;
    /// <summary>In-use files and folders seen so far (base records), and the bytes of the files.</summary>
    public long Files, Folders, Bytes;
    /// <summary>Names whose parent folder was not found (deleted or reused while scanning).</summary>
    public int Orphans { get; private set; }

    /// <summary>Take in one parsed record. Records that are not in use are ignored.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // hot from the first record: no slow first tier
    public void Add(MftRecordInfo r)
    {
        if (!r.InUse || r.Record >= (uint)_count) return;
        ulong baseRef = r.BaseRef & MftParser.RecordMask;
        int b = r.BaseRef == 0 ? (int)r.Record : baseRef < (ulong)_count ? (int)baseRef : -1;
        if (b < 0) return;
        if (r.BaseRef == 0)
        {
            _flags[b] |= (byte)(InUse | (r.IsDirectory ? Dir : 0));
            _seq[b] = r.Sequence;
            if (r.HasStandardInfo)
            {
                _modified[b] = (int)Math.Clamp(r.Modified / TimeSpan.TicksPerMinute, 0, int.MaxValue);
                _attrs[b] = r.Attributes;
            }
            if (r.IsDirectory) Folders++; else Files++;
        }
        if (r.HasData)
        {
            _size[b] = r.DataSize;
            _alloc[b] = r.DataAllocated;
            if (r.DataResident) _flags[b] |= Resident;
            Bytes += r.DataSize;
        }
        _meta[b] += r.AllocatedClusters;
        if (r.ReparseTag != 0) _tags[b] = r.ReparseTag;
        // The DOS 8.3 alias of a long name is the same link under another name: leave it out.
        // Everything else (Win32, POSIX, Win32-and-DOS) is a name of its own, one per hard link.
        foreach (var n in r.Names)
        {
            if (n.Namespace == 2) continue;
            if (_names == _nRec.Length)
            {
                int cap = _names * 2;
                Array.Resize(ref _nRec, cap); Array.Resize(ref _nParent, cap);
                Array.Resize(ref _nId, cap); Array.Resize(ref _nLen, cap);
            }
            _nRec[_names] = b;
            _nParent[_names] = n.ParentRef;
            _nId[_names] = _pool.Add(r.NameOf(n), out _nLen[_names]);
            _names++;
        }
    }

    private static bool IsCloudTag(uint tag) => (tag & 0xFFFF0FFF) == 0x9000001A;

    /// <summary>A cloud file whose content is not on this PC: marked Offline or RecallOnDataAccess,
    /// or a cloud placeholder (cloud reparse tag) whose content takes no cluster at all.</summary>
    private bool IsOnlineOnly(int rec) =>
        (_attrs[rec] & CloudOffline) != 0
        || ((_attrs[rec] & AttrReparse) != 0 && _tags.TryGetValue(rec, out uint tag) && IsCloudTag(tag)
            && _size[rec] > 0 && _alloc[rec] == 0 && (_flags[rec] & Resident) == 0);

    private bool IsDir(int rec) => (_flags[rec] & (InUse | Dir)) == (InUse | Dir);

    /// <summary>
    /// Turn the records into a tree rooted at <paramref name="rootPath"/>: the volume's root
    /// folder, or the folder at <paramref name="subPath"/> (relative to the volume root) when given.
    /// Folders are added breadth first, so every folder's files and sub-folders are contiguous and
    /// a child always comes after its parent, as <see cref="StorageTree"/> requires.
    /// <para>
    /// For the volume root, the NTFS system files (records 0 to 23: $MFT, $LogFile, $Bitmap, ...,
    /// and the $Extend folder with the change journal) are not listed among the user's folders,
    /// exactly as a directory listing hides them; they go into one <see cref="MetadataFolderName"/>
    /// folder, sized by the clusters they take, together with the space of every folder's index.
    /// </para>
    /// </summary>
    /// <exception cref="DirectoryNotFoundException"><paramref name="subPath"/> is not a folder on the volume.</exception>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // hot from the first record: no slow first tier
    public StorageTree Build(string rootPath, string? subPath, int cluster, CancellationToken ct = default)
    {
        // Bucket every valid name by its parent folder (a counting sort: two int arrays).
        var start = new int[_count + 1];
        var valid = new bool[_names];
        int orphans = 0;
        for (int e = 0; e < _names; e++)
        {
            int rec = _nRec[e];
            ulong pref = _nParent[e] & MftParser.RecordMask;
            if ((_flags[rec] & InUse) == 0) continue;
            if (pref >= (ulong)_count || (int)pref == rec || !IsDir((int)pref) || _seq[(int)pref] != (ushort)(_nParent[e] >> 48))
            {
                if ((int)pref != rec) orphans++;
                continue;
            }
            valid[e] = true;
            start[(int)pref + 1]++;
        }
        Orphans = orphans;
        for (int i = 0; i < _count; i++) start[i + 1] += start[i];
        var order = new int[start[_count]];
        var fill = (int[])start.Clone();
        for (int e = 0; e < _names; e++)
            if (valid[e]) order[fill[(int)(_nParent[e] & MftParser.RecordMask)]++] = e;
        fill = null;
        valid = null;

        int rootRecord = RootRecord;
        if (!IsDir(RootRecord)) throw new InvalidDataException("The volume's root folder was not found in the MFT.");
        if (!string.IsNullOrEmpty(subPath))
        {
            foreach (var part in subPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            {
                int next = -1;
                for (int k = start[rootRecord]; k < start[rootRecord + 1]; k++)
                {
                    int e = order[k];
                    if (IsDir(_nRec[e]) && _pool.Get(_nId[e], _nLen[e]).Equals(part, StringComparison.OrdinalIgnoreCase)) { next = _nRec[e]; break; }
                }
                if (next < 0) throw new DirectoryNotFoundException($"{subPath} was not found in the MFT.");
                rootRecord = next;
            }
        }
        bool volumeRoot = rootRecord == RootRecord;

        var tree = new StorageTree(rootPath) { ClusterSize = cluster };
        var visited = new bool[_count];
        visited[rootRecord] = true;
        var queue = new Queue<(int TreeDir, int Record, bool Meta)>();
        queue.Enqueue((StorageTree.Root, rootRecord, false));
        var dirs = new List<(string Name, int LastWrite)>(64);
        var dirRecs = new List<int>(64);
        var files = new List<StorageTree.RawFile>(256);
        var metaEntries = new List<int>();
        char[] names = new char[8192];
        int links = 0, metaDir = -1, steps = 0, nameUsed = 0;
        long indexBytes = 0;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Fill(int dirRecord, bool meta, bool collectMeta)
        {
            dirs.Clear(); dirRecs.Clear(); files.Clear();
            int used = 0;
            for (int k = start[dirRecord]; k < start[dirRecord + 1]; k++)
            {
                int e = order[k], child = _nRec[e];
                if (collectMeta && child < FirstUserRecord) { metaEntries.Add(e); continue; }
                if ((_flags[child] & Dir) != 0)
                {
                    // A junction, a symbolic link or a mount point is a folder with a reparse
                    // point: counted, never followed. A cloud (OneDrive) folder is followed.
                    if ((_attrs[child] & AttrReparse) != 0 && !(_tags.TryGetValue(child, out uint tag) && IsCloudTag(tag)))
                    {
                        links++;
                        continue;
                    }
                    if (visited[child]) continue;   // a corrupt table could loop; a folder is listed once
                    visited[child] = true;
                    dirs.Add((_pool.Get(_nId[e], _nLen[e]), _modified[child]));
                    dirRecs.Add(child);
                    if (!meta) indexBytes += _meta[child] * cluster;
                    continue;
                }
                int len = _nLen[e];
                if (used + len > names.Length) Array.Resize(ref names, Math.Max(names.Length * 2, used + len));
                int chars = _pool.CopyChars(_nId[e], _nLen[e], names.AsSpan(used));
                bool cloud = !meta && IsOnlineOnly(child);
                // On disk: every cluster the file's record holds, not only the main stream's. A
                // file compressed by Windows (CompactOS, compact.exe: WOF) keeps its content in a
                // WofCompressedData stream and its main stream empty; alternate streams count too.
                long size = meta ? _meta[child] * cluster : _size[child];
                long alloc = _meta[child] * cluster;
                files.Add(new StorageTree.RawFile(used, chars, size, cloud ? 0 : alloc, _modified[child], cloud));
                used += chars;
            }
            if (collectMeta && metaEntries.Count > 0) { dirs.Add((MetadataFolderName, _modified[RootRecord])); dirRecs.Add(-1); }
            nameUsed = used;
        }

        void Drain()
        {
            while (queue.Count > 0)
            {
                if ((++steps & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
                var (td, rec, meta) = queue.Dequeue();
                Fill(rec, meta, collectMeta: volumeRoot && rec == RootRecord && !meta);
                int[] ids = tree.Commit(td, dirs, files, names.AsSpan(0, nameUsed), denied: false);
                for (int i = 0; i < ids.Length; i++)
                {
                    if (dirRecs[i] < 0) metaDir = ids[i];
                    else queue.Enqueue((ids[i], dirRecs[i], meta));
                }
            }
        }

        Drain();
        if (metaDir >= 0)
        {
            // The NTFS metadata, after the user's folders so that the folder indexes are known.
            dirs.Clear(); dirRecs.Clear(); files.Clear();
            indexBytes += _meta[RootRecord] * cluster;
            int used = 0;
            void AddFile(string name, long bytes, int modified)
            {
                if (used + name.Length > names.Length) Array.Resize(ref names, Math.Max(names.Length * 2, used + name.Length));
                name.CopyTo(names.AsSpan(used));
                files.Add(new StorageTree.RawFile(used, name.Length, bytes, bytes, modified, false));
                used += name.Length;
            }
            foreach (int e in metaEntries)
            {
                int child = _nRec[e];
                if ((_flags[child] & Dir) != 0)
                {
                    if (visited[child]) continue;
                    visited[child] = true;
                    dirs.Add((_pool.Get(_nId[e], _nLen[e]), _modified[child]));
                    dirRecs.Add(child);
                }
                else AddFile(_pool.Get(_nId[e], _nLen[e]), _meta[child] * cluster, _modified[child]);
            }
            if (indexBytes > 0) AddFile(FolderIndexesName, indexBytes, _modified[RootRecord]);
            int[] ids = tree.Commit(metaDir, dirs, files, names.AsSpan(0, used), denied: false);
            for (int i = 0; i < ids.Length; i++) queue.Enqueue((ids[i], dirRecs[i], true));
            Drain();
            tree.MetadataFolder = metaDir;
            tree.MarkSystem(metaDir);
        }

        tree.SkippedLinks = links;
        tree.Aggregate();
        return tree;
    }
}
