using System.Globalization;
using FluentAssertions;
using PowerX.Core.Diagnostics;
using Xunit;

namespace PowerX.Core.Tests;

public class ListCapTests
{
    [Fact]
    public void No_note_when_everything_is_shown()
    {
        ListCap.Note(400, 400).Should().BeNull();
        ListCap.Note(400, 12).Should().BeNull();
        ListCap.Note(0, 0).Should().BeNull();
    }

    [Fact]
    public void A_capped_list_says_how_much_is_hidden_and_how_to_reach_it()
    {
        var prior = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            ListCap.Note(400, 1234).Should().Be(
                "Showing the first 400 of 1,234. Search to narrow the list, or use Export CSV for all of them.");
            ListCap.Note(400, 401, "The rest are smaller.").Should().Be("Showing the first 400 of 401. The rest are smaller.");
            ListCap.Note(10, 20, "").Should().Be("Showing the first 10 of 20.");
        }
        finally { CultureInfo.CurrentCulture = prior; }
    }
}
