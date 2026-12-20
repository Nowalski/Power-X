using FluentAssertions;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Behaviour of the allocation-saving shortcuts on the sampling hot paths.</summary>
public class PerfHotPathTests
{
    [Fact]
    public void ReuseName_returns_the_previous_string_when_the_characters_match()
    {
        string previous = new("chrome.exe".ToCharArray());
        string result = ProcessProvider.ReuseName(previous, "chrome.exe".AsSpan());
        result.Should().BeSameAs(previous);
    }

    [Fact]
    public void ReuseName_makes_a_new_string_when_the_name_changed_or_there_was_none()
    {
        ProcessProvider.ReuseName("chrome.exe", "msedge.exe".AsSpan()).Should().Be("msedge.exe");
        ProcessProvider.ReuseName("chrome.exe", "Chrome.exe".AsSpan()).Should().Be("Chrome.exe");
        ProcessProvider.ReuseName(null, "svchost.exe".AsSpan()).Should().Be("svchost.exe");
        ProcessProvider.ReuseName("a", ReadOnlySpan<char>.Empty).Should().Be("");
    }
}
