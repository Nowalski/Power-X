using FluentAssertions;
using PowerX.Core.Interop;
using Xunit;

namespace PowerX.Core.Tests;

public class LogicalProcessorCountTests
{
    [Fact]
    public void System_processor_count_is_never_below_what_this_process_can_use() =>
        Kernel32.SystemLogicalProcessorCount().Should().BeGreaterThanOrEqualTo(Environment.ProcessorCount);
}

public class ConfigBundleNullEntriesTests
{
    [Fact]
    public void Null_lists_and_null_entries_in_a_setup_file_are_dropped_not_kept()
    {
        var b = PowerX.Core.Transactions.ConfigBundleService.FromJson(
            """{"Schema":"powerx.config/1","PowerXVersion":null,"AppliedTweaks":[null,"explorer.show-extensions"," "],"RemovedApps":null}""");
        b.Should().NotBeNull();
        b!.AppliedTweaks.Should().Equal("explorer.show-extensions");
        b.RemovedApps.Should().BeEmpty();
        b.PowerXVersion.Should().BeEmpty();
    }

    [Fact]
    public void A_file_without_a_schema_is_not_a_setup_file() =>
        PowerX.Core.Transactions.ConfigBundleService.FromJson("""{"Schema":null}""").Should().BeNull();
}
