using FluentAssertions;
using PowerX.Core.Diagnostics;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// The text an Export button shows when the CSV cannot be written. The locked case is real: the
/// test holds a file open with no sharing, as Excel does, and writes over it the way CsvExport does.
/// </summary>
public class FileSaveErrorsTests
{
    [Fact]
    public void A_file_held_open_without_sharing_reads_as_open_in_another_program()
    {
        if (!OperatingSystem.IsWindows()) return;
        string dir = Path.Combine(Path.GetTempPath(), "powerx-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "locked.csv");
        File.WriteAllText(path, "a,b\n");
        try
        {
            Exception? caught;
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                caught = Record.Exception(() => SafeFile.ReplaceText(path, "x"));

            Directory.GetFiles(dir).Should().Equal(path);
            File.ReadAllText(path).Should().Be("a,b\n");

            caught.Should().BeAssignableTo<IOException>();
            FileSaveErrors.IsFileInUse(caught!).Should().BeTrue();
            FileSaveErrors.Describe(caught!).Should().Be(
                "Could not save the CSV: the file is open in another program (Excel?). Close it and try again.");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLink(string name, string existing, nint security);

    [Fact]
    public void An_export_replaces_the_name_without_writing_to_another_hard_link()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("powerx-test-");
        try
        {
            string original = Path.Combine(dir.FullName, "original.txt");
            string export = Path.Combine(dir.FullName, "export.csv");
            File.WriteAllText(original, "original");
            CreateHardLink(export, original, 0).Should().BeTrue();
            SafeFile.ReplaceText(export, "\uFEFFa,b");
            File.ReadAllText(original).Should().Be("original");
            File.ReadAllBytes(export).Should().Equal(new byte[] { 0xef, 0xbb, 0xbf, 97, 44, 98 });
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Access_denied_keeps_the_windows_message_and_says_what_to_do()
    {
        var text = FileSaveErrors.Describe(new UnauthorizedAccessException("Access to the path 'C:\\x.csv' is denied."));
        text.Should().StartWith("Could not save the CSV: Access to the path 'C:\\x.csv' is denied.");
        text.Should().Contain("folder you can write to");
    }

    [Fact]
    public void Other_failures_pass_the_exception_message_through()
    {
        FileSaveErrors.Describe(new DirectoryNotFoundException("Could not find a part of the path."))
            .Should().Be("Could not save the CSV: Could not find a part of the path.");
        // A plain IOException that is not a sharing violation (disk full, say) is not blamed on Excel.
        var full = new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
        FileSaveErrors.IsFileInUse(full).Should().BeFalse();
        FileSaveErrors.Describe(full, "the report").Should().Be("Could not save the report: There is not enough space on the disk.");
    }

    [Fact]
    public void A_lock_violation_counts_as_in_use_too()
    {
        FileSaveErrors.IsFileInUse(new IOException("locked", unchecked((int)0x80070021))).Should().BeTrue();
    }
}
