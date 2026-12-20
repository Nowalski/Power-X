using FluentAssertions;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>The image path of a process deeper than 1024 characters came back as null.</summary>
public class ProcessImagePathBufferTests
{
    private static ProcessDetailsProvider.BufferQuery Fake(string path, List<int> tried, Action<int> setError) =>
        (Span<char> buf, ref uint size) =>
        {
            tried.Add(buf.Length);
            if (path.Length + 1 > buf.Length) { setError(122); return false; }
            path.AsSpan().CopyTo(buf);
            size = (uint)path.Length;
            return true;
        };

    [Fact]
    public void A_long_path_is_read_with_a_bigger_buffer()
    {
        string path = @"\\?\C:\" + string.Join('\\', Enumerable.Repeat(new string('d', 200), 15)) + @"\app.exe";
        var tried = new List<int>();
        int error = 0;
        ProcessDetailsProvider.ReadGrowing(Fake(path, tried, e => error = e), () => error).Should().Be(path);
        tried.Should().Equal(1024, 2048, 4096);
    }

    [Fact]
    public void A_short_path_takes_one_call()
    {
        var tried = new List<int>();
        int error = 0;
        ProcessDetailsProvider.ReadGrowing(Fake(@"C:\a.exe", tried, e => error = e), () => error).Should().Be(@"C:\a.exe");
        tried.Should().HaveCount(1);
    }

    [Fact]
    public void Another_error_gives_up_at_once()
    {
        int calls = 0;
        ProcessDetailsProvider.ReadGrowing((Span<char> _, ref uint _) => { calls++; return false; }, () => 5).Should().BeNull();
        calls.Should().Be(1);
    }

    [Fact]
    public void A_query_that_never_fits_stops_past_the_longest_path()
    {
        var tried = new List<int>();
        ProcessDetailsProvider.ReadGrowing((Span<char> b, ref uint _) => { tried.Add(b.Length); return false; }, () => 122).Should().BeNull();
        tried.Last().Should().Be(ProcessDetailsProvider.MaxPathChars + 1);
        tried.Should().HaveCountLessThan(10);
    }
}
