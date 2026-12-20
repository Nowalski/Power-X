using FluentAssertions;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>The arguments a delay task passes to the program, taken from the Run command.</summary>
public class StartupDelayArgumentsTests
{
    [Theory]
    [InlineData(@"C:\Tools\webapp.exe\app.exe --min", "--min")]
    [InlineData(@"C:\Program Files\Contoso\sync.exe /background --from C:\sync.exe.cfg", @"/background --from C:\sync.exe.cfg")]
    [InlineData(@"""C:\Program Files\Contoso\sync.exe"" --tray", "--tray")]
    [InlineData(@"C:\Apps\agent.exe", "")]
    [InlineData(@"%ProgramFiles%\Contoso\sync.exe -s", "-s")]
    public void Arguments_start_where_the_program_path_ends(string command, string args)
        => StartupDelay.ArgumentsFrom(command).Should().Be(args);
}
