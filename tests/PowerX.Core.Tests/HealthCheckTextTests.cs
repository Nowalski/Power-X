using FluentAssertions;
using PowerX.Core.Diagnostics;
using Xunit;

namespace PowerX.Core.Tests;

public class HealthCheckTextTests
{
    private static EventGroup Group(EventLevel2 level, int count, int id) => new()
    {
        Log = "System", Provider = "Microsoft-Windows-Kernel-Power", EventId = id, Level = level, Count = count,
        FirstSeen = DateTimeOffset.Now, LastSeen = DateTimeOffset.Now,
    };

    [Fact]
    public void Critical_events_are_counted_by_occurrence_not_by_group()
    {
        var r = HealthCheck.CriticalEventsItem(
            [Group(EventLevel2.Critical, 12, 41), Group(EventLevel2.Critical, 1, 42), Group(EventLevel2.Error, 30, 7)]);
        r.Should().NotBeNull();
        r!.Title.Should().Be("13 critical events in the last 7 days");
        r.NavigateTag.Should().Be("events");
    }

    [Fact]
    public void No_critical_events_no_item() =>
        HealthCheck.CriticalEventsItem([Group(EventLevel2.Error, 5, 7)]).Should().BeNull();

    [Theory]
    [InlineData(1, "1 crash or hang in the last 7 days")]
    [InlineData(3, "3 crashes or hangs in the last 7 days")]
    public void Crash_count_reads_as_english(int n, string title) =>
        HealthCheck.CrashesItem(n)!.Title.Should().Be(title);

    [Fact]
    public void No_crashes_no_item() => HealthCheck.CrashesItem(0).Should().BeNull();
}
