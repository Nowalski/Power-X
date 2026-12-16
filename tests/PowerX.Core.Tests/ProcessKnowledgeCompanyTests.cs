using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

public class ProcessKnowledgeCompanyTests
{
    [Theory]
    [InlineData("Brave Software, Inc.")]
    [InlineData("Brave Software, Inc")]
    [InlineData("Contoso Ltd. ")]
    public void CompanyEndingInAFullStopIsNotFollowedByAnother(string company)
    {
        var e = ProcessKnowledge.Explain("someunknowntool123.exe", @"C:\Tools\someunknowntool123.exe", company);
        Assert.DoesNotContain("..", e.Summary);
        Assert.Contains(company.TrimEnd().TrimEnd('.') + ".", e.Summary);
    }
}
