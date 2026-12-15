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
