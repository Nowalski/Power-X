using FluentAssertions;
using PowerX.Core.Diagnostics;
using Xunit;

namespace PowerX.Core.Tests;

public class HostsFileTests
{
    private const string Stock = """
        # Copyright (c) 1993-2009 Microsoft Corp.
        #
        # For example:
        #
        #      102.54.94.97     rhino.acme.com          # source server
        #       38.25.63.10     x.acme.com              # x client host

        # localhost name resolution is handled within DNS itself.
        #	127.0.0.1       localhost
        #	::1             localhost
        """;

    [Fact]
    public void The_stock_windows_hosts_file_has_no_entries()
    {
        var r = HostsFile.Analyze("hosts", Stock.Replace("\n", "\r\n"));
        r.Entries.Should().BeEmpty("every line in the stock file is a comment");
        r.Findings.Should().BeEmpty();
    }

    [Fact]
    public void Entries_parse_multiple_names_per_line_and_skip_garbage()
    {
        var list = HostsFile.Parse("127.0.0.1\tlocalhost  me.local # mine\nnot-an-ip example.com\n0.0.0.0 ads.example.com.\n");
        list.Select(e => e.Host).Should().Equal("localhost", "me.local", "ads.example.com");
        list[2].Line.Should().Be(3);
        list[2].IsBlock.Should().BeTrue();
    }

    [Theory]
    [InlineData("0.0.0.0", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.1.2.3", true)]
    [InlineData("::1", true)]
    [InlineData("::", true)]
    [InlineData("192.168.1.10", false)]
    [InlineData("203.0.113.5", false)]
    public void Block_addresses_are_loopback_or_null(string address, bool block)
        => HostsFile.IsBlockAddress(address).Should().Be(block);

    [Fact]
    public void An_ad_and_telemetry_blocklist_is_not_a_finding()
    {
        var r = HostsFile.Analyze("hosts", """
            0.0.0.0 doubleclick.net
            0.0.0.0 vortex.data.microsoft.com
            0.0.0.0 settings-win.data.microsoft.com
            127.0.0.1 localhost
            192.168.1.20 nas.home
            """);
        r.Entries.Should().HaveCount(5);
        r.Blocked.Should().Be(4);
        r.Findings.Should().BeEmpty();
        HealthCheck.HostsItems(r).Should().BeEmpty();
    }

    [Fact]
    public void A_redirected_login_site_and_a_blocked_scanner_are_high_findings()
    {
        var r = HostsFile.Analyze("hosts", """
            203.0.113.7 login.microsoftonline.com www.paypal.com
            0.0.0.0 www.malwarebytes.com
            0.0.0.0 notmicrosoft.com
            """);

        r.Findings.Select(f => (f.Kind, f.Entry.Host)).Should().Equal(
            (HostsFindingKind.Redirect, "login.microsoftonline.com"),
            (HostsFindingKind.Redirect, "www.paypal.com"),
            (HostsFindingKind.SecurityBlocked, "www.malwarebytes.com"));

        var items = HealthCheck.HostsItems(r);
        items.Should().HaveCount(2).And.OnlyContain(i => i.Impact == RecommendationImpact.High);
        items[0].Title.Should().Be("The hosts file sends 2 well-known sites elsewhere");
        items[0].Detail.Should().Contain("login.microsoftonline.com is sent to 203.0.113.7").And.Contain("line 1");
        items[1].Title.Should().Be("The hosts file blocks a security service");
    }

    [Fact]
    public void Blocked_windows_update_is_a_medium_finding()
    {
        var r = HostsFile.Analyze("hosts", "0.0.0.0 fe2.update.microsoft.com\n0.0.0.0 tlu.dl.delivery.mp.microsoft.com\n");
        r.Findings.Should().OnlyContain(f => f.Kind == HostsFindingKind.UpdatesBlocked).And.HaveCount(2);
        HealthCheck.HostsItems(r).Should().ContainSingle()
            .Which.Impact.Should().Be(RecommendationImpact.Medium);
    }

    [Fact]
    public void A_missing_hosts_file_reads_as_empty_not_as_an_error()
    {
        var r = HostsFile.Read(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "hosts"));
        r.Readable.Should().BeTrue();
        r.Entries.Should().BeEmpty();
    }

    [Fact]
    public void A_file_on_disk_is_read()
    {
        string path = Path.Combine(Path.GetTempPath(), "powerx-hosts-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(path, "198.51.100.1 www.google.com\n");
            var r = HostsFile.Read(path);
            r.Findings.Should().ContainSingle().Which.Kind.Should().Be(HostsFindingKind.Redirect);
        }
        finally { File.Delete(path); }
    }
}
