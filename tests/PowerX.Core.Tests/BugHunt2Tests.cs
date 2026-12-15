using System.Reflection;
using System.Runtime.InteropServices;
using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// Second bug hunt over the parts that change the machine: what a removal backs up, what a
/// cleanup target owns, and when the start-up delay may be added or taken off.
/// </summary>
public class BugHunt2Tests
{
    [Fact]
    public void A_removed_expand_string_Run_value_is_backed_up_unexpanded_and_with_its_type()
    {
        var (value, kind) = StartupProvider.BackupOf(@"%ProgramFiles%\App\app.exe --tray", RegistryValueKind.ExpandString);
        value.Should().Be(@"%ProgramFiles%\App\app.exe --tray");
        kind.Should().Be(RegistryValueKind.ExpandString);

        StartupProvider.BackupOf("app.exe", RegistryValueKind.String).Kind.Should().Be(RegistryValueKind.String);
        // Anything a Run key should not hold is still kept, as text.
        StartupProvider.BackupOf(42, RegistryValueKind.DWord).Should().Be(("42", RegistryValueKind.String));
    }
}
