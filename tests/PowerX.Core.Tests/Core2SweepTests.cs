using System.Text;
using FluentAssertions;
using PowerX.Core.Diagnostics.Crash;
using Xunit;

namespace PowerX.Core.Tests;

public class Core2WerLocalizedTests
{
    private static string WriteWer(string body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"Report-{Guid.NewGuid():N}.wer");
        File.WriteAllText(path, body, Encoding.Unicode);
        return path;
    }

    [Fact]
    public void German_APPCRASH_labels_still_give_module_and_exception_code()
    {
        var wer = WriteWer(string.Join("\r\n",
            "Version=1",
            "EventType=APPCRASH",
            "AppName=Contoso Widget",
            "Sig[0].Name=Anwendungsname",
            "Sig[0].Value=widget.exe",
            "Sig[1].Name=Anwendungsversion",
            "Sig[1].Value=2.3.4.5",
            "Sig[2].Name=Anwendungszeitstempel",
            "Sig[2].Value=5f3a1b2c",
            "Sig[3].Name=Fehlermodulname",
            "Sig[3].Value=nvwgf2umx.dll",
            "Sig[4].Name=Fehlermodulversion",
            "Sig[4].Value=31.0.15.3623",
            "Sig[5].Name=Fehlermodulzeitstempel",
            "Sig[5].Value=64a1b2c3",
            "Sig[6].Name=Ausnahmecode",
            "Sig[6].Value=c0000005"));
        try
        {
            var r = WerReportReader.Parse(wer, Path.GetDirectoryName(wer)!, File.GetLastWriteTime(wer))!;
            r.AppName.Should().Be("widget.exe");
            r.AppVersion.Should().Be("2.3.4.5");
            r.FaultModule.Should().Be("nvwgf2umx.dll");
            r.FaultModuleVersion.Should().Be("31.0.15.3623");
            r.ExceptionCode.Should().Be("c0000005");
        }
        finally { File.Delete(wer); }
    }

    [Fact]
    public void French_CLR20r3_and_hang_reports_fall_back_to_positions()
    {
        var clr = WriteWer(string.Join("\r\n",
            "EventType=CLR20r3",
            "Sig[0].Name=Signature du problème 01",
            "Sig[0].Value=myapp.exe",
            "Sig[3].Name=Signature du problème 04",
            "Sig[3].Value=System.Private.CoreLib",
            "Sig[8].Name=Signature du problème 09",
            "Sig[8].Value=System.NullReferenceException"));
        var hang = WriteWer(string.Join("\r\n",
            "EventType=AppHangB1",
            "Sig[0].Name=Nom de l’application",
            "Sig[0].Value=editor.exe",
            "Sig[4].Name=Type de blocage",
            "Sig[4].Value=134217728"));
        try
        {
            var c = WerReportReader.Parse(clr, Path.GetDirectoryName(clr)!, File.GetLastWriteTime(clr))!;
            c.AppName.Should().Be("myapp.exe");
            c.FaultModule.Should().Be("System.Private.CoreLib");
            c.ManagedExceptionType.Should().Be("System.NullReferenceException");

            var h = WerReportReader.Parse(hang, Path.GetDirectoryName(hang)!, File.GetLastWriteTime(hang))!;
            h.AppName.Should().Be("editor.exe");
            h.HangType.Should().Be("134217728");
            h.ExceptionCode.Should().BeNull();
        }
        finally { File.Delete(clr); File.Delete(hang); }
    }
}
