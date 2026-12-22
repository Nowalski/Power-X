using FluentAssertions;
using PowerX.Cli;
using Xunit;

namespace PowerX.Core.Tests;

public class Sweep9s7Tests
{
    [Theory]
    [InlineData("D:\"", "D:\\")]                          // "D:\" as cmd and PowerShell pass it on
    [InlineData(@"C:\My Folder""", @"C:\My Folder")]      // "C:\My Folder\"
    [InlineData("C:", @"C:\")]                            // the drive, not the current folder on it
    [InlineData(@"C:\Users", @"C:\Users")]
    [InlineData(@"\\server\share", @"\\server\share")]
    [InlineData("docs", "docs")]
    public void A_typed_folder_means_the_folder_that_was_typed(string typed, string folder) =>
        CliArgs.FolderPath(typed).Should().Be(folder);

    [Theory]
    [InlineData(new[] { "--min-mb", "500" }, false)]
    [InlineData(new[] { "--min-mb", "500", "--files" }, true)]
    [InlineData(new[] { "--min-mb", "500", "--old", "30d" }, true)]
    [InlineData(new[] { "--files" }, true)]
    public void An_option_that_would_be_ignored_is_an_error(string[] args, bool ok)
    {
        var a = CliArgs.Parse(args, flags: ["--files"], options: ["--min-mb", "--old"]);
        a.OnlyWith("--min-mb", "--files", "--old");

        a.Ok.Should().Be(ok);
        if (!ok) a.Error.Should().Be("--min-mb goes with --files or --old");
    }
}
