namespace PowerX.Core.Diagnostics.Storage;

/// <summary>What kind of file something is, by its extension. One byte per file in the scan.</summary>
public enum FileCategory : byte
{
    Other = 0,
    Videos,
    Pictures,
    Music,
    Documents,
    Archives,
    Installers,
    Code,
    System,
}

/// <summary>
/// The extension table behind <see cref="FileCategory"/>. Deliberately small and boring: it answers
/// "is my space videos, or installers I forgot in Downloads", not "what program opens this".
/// An extension that could mean two things goes where it usually takes space (<c>.ts</c> is
/// TypeScript far more often than a transport stream on a desktop).
/// </summary>
public static class FileCategories
{
    public static readonly IReadOnlyList<FileCategory> All =
    [
        FileCategory.Videos, FileCategory.Pictures, FileCategory.Music, FileCategory.Documents,
        FileCategory.Archives, FileCategory.Installers, FileCategory.Code, FileCategory.System,
        FileCategory.Other,
    ];

    private static readonly Dictionary<string, FileCategory> Map = Build();

    private static readonly Dictionary<string, FileCategory>.AlternateLookup<ReadOnlySpan<char>> SpanLookup =
        Map.GetAlternateLookup<ReadOnlySpan<char>>();

    public static string Label(FileCategory c) => c switch
    {
        FileCategory.Videos => "Videos",
        FileCategory.Pictures => "Pictures",
        FileCategory.Music => "Music",
        FileCategory.Documents => "Documents",
        FileCategory.Archives => "Archives and disk images",
        FileCategory.Installers => "Installers",
        FileCategory.Code => "Code and build output",
        FileCategory.System => "Programs and system files",
        _ => "Other",
    };

    /// <summary>The category of a file name (or path), from the text after its last dot.</summary>
    public static FileCategory Of(ReadOnlySpan<char> fileName)
    {
        int slash = fileName.LastIndexOfAny('\\', '/');
        if (slash >= 0) fileName = fileName[(slash + 1)..];
        int dot = fileName.LastIndexOf('.');
        if (dot <= 0 || dot == fileName.Length - 1) return FileCategory.Other;   // ".gitignore", "README", "name."
        var ext = fileName[(dot + 1)..];
        if (ext.Length > 16) return FileCategory.Other;
        return SpanLookup.TryGetValue(ext, out var c) ? c : FileCategory.Other;
    }

    private static Dictionary<string, FileCategory> Build()
    {
        var d = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase);
        void Add(FileCategory c, string list)
        {
            foreach (var e in list.Split(' ', StringSplitOptions.RemoveEmptyEntries)) d[e] = c;
        }
        Add(FileCategory.Videos, "mp4 m4v mkv avi mov wmv webm flv mpg mpeg m2ts mts vob 3gp ogv rmvb");
        Add(FileCategory.Pictures, "jpg jpeg png gif bmp tif tiff webp heic heif avif raw cr2 cr3 nef arw dng orf rw2 psd xcf svg ico jxl");
        Add(FileCategory.Music, "mp3 flac wav aac m4a ogg oga opus wma aiff aif alac mid midi ape");
        Add(FileCategory.Documents, "pdf doc docx xls xlsx xlsm ppt pptx odt ods odp rtf txt md csv epub mobi one pages numbers key xps");
        Add(FileCategory.Archives, "zip 7z rar tar gz tgz bz2 xz zst lz4 iso img vhd vhdx vmdk vdi qcow2 wim esd");
        Add(FileCategory.Installers, "msi msp msu msix msixbundle appx appxbundle cab apk dmg deb rpm pkg");
        Add(FileCategory.Code, "cs vb fs cpp cc c h hpp js mjs ts tsx jsx py rb go rs java kt swift php " +
                               "obj o pdb ilk idb ipch pch lib a so class jar war whl nupkg pyc map tlog");
        Add(FileCategory.System, "exe dll sys drv mui cat ocx cpl efi evtx etl dmp mdmp pf blf regtrans-ms");
        return d;
    }
}
