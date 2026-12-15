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

public class ChangeLogNullFieldTests
{
    [Fact]
    public void A_line_with_a_null_tweak_id_is_skipped_and_the_rest_still_reads()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"px-null-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "h.jsonl");
        try
        {
            File.WriteAllLines(path,
            [
                """{"TweakId":null,"TweakName":"x","Action":0,"PreviousState":"Default","ResultingState":"Applied","Success":true,"Timestamp":"2026-12-01T00:00:00+00:00"}""",
                """{"TweakId":"a","TweakName":"A","Action":0,"PreviousState":"Default","ResultingState":"Applied","Success":true,"Timestamp":"2026-12-01T00:00:00+00:00"}""",
            ]);
            var log = new PowerX.Core.Transactions.ChangeLog(path);
            log.ReadAll().Select(r => r.TweakId).Should().Equal("a");
            log.RevertableChanges().Select(r => r.TweakId).Should().Equal("a");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
